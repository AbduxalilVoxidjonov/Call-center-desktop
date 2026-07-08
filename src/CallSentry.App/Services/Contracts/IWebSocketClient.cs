using CallSentry.App.Models;

namespace CallSentry.App.Services.Contracts;

/// <summary>
/// Persistent WebSocket connection to the CRM backend, matching the Android app's
/// WebSocketClient.kt protocol exactly:
///   - connect to wss://.../ws?token=JWT AND send Authorization: Bearer JWT header
///   - protocol-level keepalive ping every 20s
///   - app-level "presence" heartbeat every 30s
///   - reply to server {"action":"ping"} with a presence message immediately
///   - reconnect with exponential backoff: 2s,4s,8s,16s,32s, capped at 60s
/// Implementations must raise StateChanged on every transition and CommandReceived
/// for every decoded server->client message.
/// </summary>
public interface IWebSocketClient
{
    event Action<WsIncomingCommand>? CommandReceived;
    event Action<ConnectionState>? StateChanged;

    ConnectionState State { get; }

    Task ConnectAsync(string wsUrl, string token, CancellationToken ct = default);
    Task DisconnectAsync();

    Task SendAckAsync(string commandId, bool success);
    Task SendPresenceAsync(string agentId, bool online);

    /// <summary>Called by SipGatewayService / ApiClient consumers when OS network state changes, to skip the backoff wait and retry immediately.</summary>
    void NotifyNetworkAvailable();
}
