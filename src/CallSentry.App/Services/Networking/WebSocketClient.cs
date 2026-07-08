using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;
using Serilog;

namespace CallSentry.App.Services.Networking;

/// <summary>
/// Persistent WebSocket connection to the CRM backend, matching the Android app's
/// WebSocketClient.kt protocol exactly (see <see cref="IWebSocketClient"/> for the
/// full contract). Owns a background "run loop" that connects, receives frames,
/// and reconnects with exponential backoff forever until <see cref="DisconnectAsync"/>
/// is called, plus a separate 30s app-level presence heartbeat loop.
/// </summary>
public class WebSocketClient : IWebSocketClient, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly int[] BackoffSecondsSchedule = { 2, 4, 8, 16, 32 };
    private const int MaxBackoffSeconds = 60;

    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private ClientWebSocket? _socket;
    private CancellationTokenSource? _lifetimeCts;
    private CancellationTokenSource? _backoffCts;
    private Task? _runLoopTask;
    private Task? _heartbeatLoopTask;

    private string? _wsUrl;
    private string? _token;
    private string? _lastAgentId;
    private volatile bool _stopping = true;

    public event Action<WsIncomingCommand>? CommandReceived;
    public event Action<ConnectionState>? StateChanged;

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    public Task ConnectAsync(string wsUrl, string token, CancellationToken ct = default)
    {
        _wsUrl = wsUrl;
        _token = token;
        _stopping = false;

        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lifetimeToken = _lifetimeCts.Token;

        _runLoopTask = Task.Run(() => RunLoopAsync(lifetimeToken));
        _heartbeatLoopTask = Task.Run(() => HeartbeatLoopAsync(lifetimeToken));

        return Task.CompletedTask;
    }

    public async Task DisconnectAsync()
    {
        _stopping = true;
        _backoffCts?.Cancel();
        _lifetimeCts?.Cancel();

        var socket = _socket;
        if (socket is { State: WebSocketState.Open or WebSocketState.CloseReceived })
        {
            try
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "client disconnect", closeCts.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "WebSocketClient: CloseAsync during DisconnectAsync threw (ignored)");
            }
        }

        var pending = new List<Task>();
        if (_runLoopTask is not null) pending.Add(_runLoopTask);
        if (_heartbeatLoopTask is not null) pending.Add(_heartbeatLoopTask);

        try
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "WebSocketClient: background loop task faulted during shutdown (ignored)");
        }

        SafeDisposeSocket();
        SetState(ConnectionState.Disconnected);
    }

    public void NotifyNetworkAvailable()
    {
        // Cancels the in-progress Task.Delay backoff wait (if any) so RunLoopAsync
        // proceeds straight to the next reconnect attempt instead of waiting it out.
        _backoffCts?.Cancel();
    }

    public Task SendAckAsync(string commandId, bool success)
    {
        var message = new WsAckMessage
        {
            CommandId = commandId,
            Status = success ? "done" : "failed"
        };
        return SendJsonAsync(message);
    }

    public Task SendPresenceAsync(string agentId, bool online)
    {
        _lastAgentId = agentId;
        var message = new WsPresenceMessage
        {
            AgentId = agentId,
            Online = online
        };
        return SendJsonAsync(message);
    }

    private async Task RunLoopAsync(CancellationToken lifetimeToken)
    {
        var attemptIndex = 0;

        while (!_stopping && !lifetimeToken.IsCancellationRequested)
        {
            SetState(ConnectionState.Connecting);
            ClientWebSocket? socket = null;

            try
            {
                socket = new ClientWebSocket();
                var uri = BuildUri(_wsUrl!, _token!);
                socket.Options.SetRequestHeader("Authorization", $"Bearer {_token}");
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

                await socket.ConnectAsync(uri, lifetimeToken).ConfigureAwait(false);

                _socket = socket;
                attemptIndex = 0;
                SetState(ConnectionState.Connected);

                var wasError = await ReceiveLoopAsync(socket, lifetimeToken).ConfigureAwait(false);
                SetState(wasError ? ConnectionState.Error : ConnectionState.Disconnected);
            }
            catch (OperationCanceledException)
            {
                // DisconnectAsync requested shutdown.
                break;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebSocketClient: connection attempt failed for {WsUrl}", _wsUrl);
                SetState(ConnectionState.Error);
            }
            finally
            {
                _socket = null;
                try { socket?.Dispose(); } catch { /* ignore */ }
            }

            if (_stopping || lifetimeToken.IsCancellationRequested)
            {
                break;
            }

            var delaySeconds = attemptIndex < BackoffSecondsSchedule.Length
                ? BackoffSecondsSchedule[attemptIndex]
                : MaxBackoffSeconds;
            attemptIndex = Math.Min(attemptIndex + 1, BackoffSecondsSchedule.Length);

            using (var backoffCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken))
            {
                _backoffCts = backoffCts;
                try
                {
                    Log.Information("WebSocketClient: reconnecting in {DelaySeconds}s", delaySeconds);
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), backoffCts.Token).ConfigureAwait(false);
                }
                catch (TaskCanceledException)
                {
                    // Either NotifyNetworkAvailable() cancelled the wait (retry now) or
                    // DisconnectAsync cancelled the lifetime token (loop condition below exits).
                }
                finally
                {
                    _backoffCts = null;
                }
            }
        }

        SetState(ConnectionState.Disconnected);
    }

    /// <summary>
    /// Reads frames until the socket closes or errors. Returns true if it ended due to
    /// an exception (=> caller should report ConnectionState.Error), or false if it ended
    /// due to a graceful Close frame or cancellation (=> ConnectionState.Disconnected).
    /// A single malformed/undecodable frame is logged and skipped without tearing down
    /// the connection.
    /// </summary>
    private async Task<bool> ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[8192];

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            string text;
            using (var ms = new MemoryStream())
            {
                try
                {
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            Log.Information("WebSocketClient: server sent Close frame");
                            return false;
                        }

                        ms.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "WebSocketClient: receive failed");
                    return true;
                }

                text = Encoding.UTF8.GetString(ms.ToArray());
            }

            try
            {
                var command = JsonSerializer.Deserialize<WsIncomingCommand>(text, JsonOptions);
                if (command is null)
                {
                    Log.Warning("WebSocketClient: received frame that did not deserialize to a command: {Text}", text);
                    continue;
                }

                if (string.Equals(command.Action, "ping", StringComparison.OrdinalIgnoreCase))
                {
                    var agentId = _lastAgentId;
                    if (agentId is not null)
                    {
                        await SendPresenceAsync(agentId, true).ConfigureAwait(false);
                    }
                    else
                    {
                        Log.Warning("WebSocketClient: received ping but no agentId is known yet; skipping presence reply");
                    }
                }

                // Always raise CommandReceived, including for "ping" -- a CommandDispatcher
                // consuming this event should treat "ping" as a no-op since this class
                // already answers it at the transport layer above.
                CommandReceived?.Invoke(command);
            }
            catch (Exception ex)
            {
                // A single bad frame must never crash the receive loop.
                Log.Warning(ex, "WebSocketClient: failed to process received frame: {Text}", text);
            }
        }

        return false;
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var agentId = _lastAgentId;
                if (State == ConnectionState.Connected && agentId is not null)
                {
                    await SendPresenceAsync(agentId, true).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Lifetime cancelled via DisconnectAsync - normal shutdown.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "WebSocketClient: heartbeat loop terminated unexpectedly");
        }
    }

    private async Task SendJsonAsync(object payload)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open)
        {
            Log.Debug("WebSocketClient: skipping send, socket is not open");
            return;
        }

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);

        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "WebSocketClient: send failed");
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private void SetState(ConnectionState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    private void SafeDisposeSocket()
    {
        var socket = _socket;
        _socket = null;
        try
        {
            socket?.Dispose();
        }
        catch
        {
            // ignore
        }
    }

    private static Uri BuildUri(string wsUrl, string token)
    {
        var separator = wsUrl.Contains('?') ? "&" : "?";
        return new Uri($"{wsUrl}{separator}token={Uri.EscapeDataString(token)}");
    }

    public void Dispose()
    {
        _stopping = true;
        _backoffCts?.Cancel();
        _lifetimeCts?.Cancel();
        SafeDisposeSocket();
        _lifetimeCts?.Dispose();
        _sendLock.Dispose();
    }
}
