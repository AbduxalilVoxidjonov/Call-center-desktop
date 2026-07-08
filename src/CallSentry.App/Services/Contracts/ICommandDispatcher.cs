using CallSentry.App.Models;

namespace CallSentry.App.Services.Contracts;

/// <summary>
/// Routes a decoded WsIncomingCommand (from IWebSocketClient.CommandReceived) to the
/// right service (SIP dial, SMS send, logout, config_update) and reports back an ack
/// via IWebSocketClient.SendAckAsync. One instance per app; subscribed in Program.cs.
/// </summary>
public interface ICommandDispatcher
{
    Task HandleAsync(WsIncomingCommand command);
}
