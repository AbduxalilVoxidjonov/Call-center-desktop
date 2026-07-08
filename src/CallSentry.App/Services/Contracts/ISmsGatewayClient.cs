namespace CallSentry.App.Services.Contracts;

/// <summary>
/// Sends an SMS through the GSM gateway's own HTTP API (default implementation targets
/// GoIP's "sendSMS" HTTP GET API; swap the implementation if a different gateway model
/// is used — this is the one part of the system that is inherently gateway-specific).
/// </summary>
public interface ISmsGatewayClient
{
    Task<bool> SendSmsAsync(string host, int httpPort, string username, string password, string to, string text, CancellationToken ct = default);
}
