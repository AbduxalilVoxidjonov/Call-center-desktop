using System.Net.Http;
using CallSentry.App.Services.Contracts;
using Serilog;

namespace CallSentry.App.Services.Sms;

/// <summary>
/// Sends SMS through a GoIP-style GSM gateway's HTTP GET "sendSMS" API.
///
/// ADJUST TO MATCH THE ACTUAL GATEWAY MODEL'S FIRMWARE — the URL shape below targets a
/// commonly-documented GoIP HTTP SMS API shape (http://{host}:{port}/default_en/sms_send.html
/// ?username=...&password=...&smsGate=0&smsPhoneNum=...&smsContent=...) and is UNVERIFIED
/// against real hardware. Exact path/query parameter names vary by GoIP firmware/model
/// version (and by other vendors' gateways entirely); this is inherently gateway-specific
/// and is called out as an open question in the product spec. Swap SmsPathTemplate (and
/// the request-building logic below, if the parameter names differ) once the real gateway
/// model/firmware is known.
/// </summary>
public class GoIpSmsGatewayClient : ISmsGatewayClient
{
    // ADJUST TO MATCH THE ACTUAL GATEWAY MODEL'S FIRMWARE — see class remarks above.
    private const string SmsPathTemplate =
        "http://{0}:{1}/default_en/sms_send.html?username={2}&password={3}&smsGate=0&smsPhoneNum={4}&smsContent={5}";

    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    public async Task<bool> SendSmsAsync(string host, int httpPort, string username, string password, string to, string text, CancellationToken ct = default)
    {
        try
        {
            var url = string.Format(
                SmsPathTemplate,
                host,
                httpPort,
                Uri.EscapeDataString(username ?? string.Empty),
                Uri.EscapeDataString(password ?? string.Empty),
                Uri.EscapeDataString(to ?? string.Empty),
                Uri.EscapeDataString(text ?? string.Empty));

            using var response = await HttpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("SMS send failed to {Host}: HTTP {StatusCode}", host, (int)response.StatusCode);
                return false;
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(body) && body.Contains("error", StringComparison.OrdinalIgnoreCase))
            {
                Log.Warning("SMS send to {Host} reported an error in the response body", host);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SMS send failed to {Host}", host);
            return false;
        }
    }
}
