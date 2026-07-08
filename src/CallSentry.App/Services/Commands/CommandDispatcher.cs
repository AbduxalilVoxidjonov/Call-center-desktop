using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;
using Serilog;

namespace CallSentry.App.Services.Commands;

/// <summary>
/// Routes decoded WsIncomingCommand messages (from IWebSocketClient.CommandReceived) to the
/// right service and reports back an ack via IWebSocketClient.SendAckAsync.
/// </summary>
public class CommandDispatcher : ICommandDispatcher
{
    private readonly ISipGatewayService _sip;
    private readonly ISmsGatewayClient _sms;
    private readonly IWebSocketClient _ws;
    private readonly ISecureStore _secureStore;
    private readonly AppState _appState;

    public CommandDispatcher(ISipGatewayService sip, ISmsGatewayClient sms, IWebSocketClient ws, ISecureStore secureStore, AppState appState)
    {
        _sip = sip;
        _sms = sms;
        _ws = ws;
        _secureStore = secureStore;
        _appState = appState;
    }

    public async Task HandleAsync(WsIncomingCommand command)
    {
        try
        {
            switch (command.Action)
            {
                case "dial":
                {
                    var result = await _sip.DialAsync(command.Number ?? "").ConfigureAwait(false);
                    await _ws.SendAckAsync(command.CommandId ?? "", result).ConfigureAwait(false);
                    break;
                }

                case "logout":
                {
                    _secureStore.ClearSecret(SecretKeys.AuthToken);
                    _appState.IsLoggedIn = false;
                    // Ack before disconnecting since the socket is about to close.
                    await _ws.SendAckAsync(command.CommandId ?? "", true).ConfigureAwait(false);
                    await _ws.DisconnectAsync().ConfigureAwait(false);
                    break;
                }

                case "config_update":
                {
                    Log.Information("Received config_update command with {KeyCount} key(s)", command.Config?.Count ?? 0);
                    // v1: acknowledge receipt only; no config is actually applied yet.
                    await _ws.SendAckAsync(command.CommandId ?? "", true).ConfigureAwait(false);
                    break;
                }

                case "send_sms":
                {
                    var config = _secureStore.LoadConfig();
                    var password = _secureStore.LoadSecret(SecretKeys.GatewaySmsPassword);
                    if (config is null || string.IsNullOrEmpty(config.GatewayHost) || password is null)
                    {
                        Log.Warning("send_sms command received but gateway config/password is missing");
                        await _ws.SendAckAsync(command.CommandId ?? "", false).ConfigureAwait(false);
                        break;
                    }

                    var sent = await _sms.SendSmsAsync(
                        config.GatewayHost,
                        config.GatewayHttpPort,
                        config.GatewaySmsUsername,
                        password,
                        command.To ?? "",
                        command.Text ?? "").ConfigureAwait(false);

                    await _ws.SendAckAsync(command.CommandId ?? "", sent).ConfigureAwait(false);
                    break;
                }

                case "ping":
                {
                    // IWebSocketClient already answers pings with a presence message at the
                    // transport layer; nothing to do here besides observability.
                    Log.Debug("ping received");
                    break;
                }

                default:
                {
                    Log.Warning("Unknown WS command action: {Action}", command.Action);
                    if (!string.IsNullOrEmpty(command.CommandId))
                    {
                        await _ws.SendAckAsync(command.CommandId, false).ConfigureAwait(false);
                    }
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error handling WS command {Action}", command.Action);

            if (!string.IsNullOrEmpty(command.CommandId))
            {
                try
                {
                    await _ws.SendAckAsync(command.CommandId, false).ConfigureAwait(false);
                }
                catch (Exception ackEx)
                {
                    Log.Error(ackEx, "Failed to send failure ack for command {CommandId}", command.CommandId);
                }
            }
        }
    }
}
