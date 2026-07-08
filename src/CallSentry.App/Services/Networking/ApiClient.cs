using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;
using Serilog;

namespace CallSentry.App.Services.Networking;

/// <summary>
/// REST implementation of <see cref="IApiClient"/> against the fixed CRM backend
/// contract (same /api/mobile/* endpoints the production Android app uses).
/// Long-lived singleton: owns one HttpClient for the app's lifetime.
/// </summary>
public class ApiClient : IApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly HttpClient _httpClient;

    public ApiClient()
    {
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public async Task<LoginResult> LoginAsync(string serverUrl, string login, string password, CancellationToken ct = default)
    {
        var url = CombineUrl(serverUrl, "/api/mobile/auth/login");
        var payload = new { login, password };

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent(payload)
        };

        try
        {
            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            await EnsureSuccessAsync(response, "login", ct).ConfigureAwait(false);

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var result = JsonSerializer.Deserialize<LoginResult>(body, JsonOptions);
            if (result is null)
            {
                throw new InvalidOperationException("Login response body was empty or invalid JSON.");
            }

            return result;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            Log.Warning(ex, "ApiClient.LoginAsync failed for {ServerUrl}", serverUrl);
            throw;
        }
    }

    public async Task<string> PostCallMetadataAsync(string serverUrl, string token, CallRecord call, CancellationToken ct = default)
    {
        var url = CombineUrl(serverUrl, "/api/mobile/calls");

        var payload = new
        {
            direction = call.Direction == CallDirection.Inbound ? "inbound" : "outbound",
            remoteNumber = call.RemoteNumber,
            contactName = call.ContactName,
            startedAt = call.StartedAt,
            answeredAt = call.AnsweredAt,
            endedAt = call.EndedAt,
            durationSec = call.DurationSec
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        try
        {
            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            await EnsureSuccessAsync(response, "post call metadata", ct).ConfigureAwait(false);

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);

            if (!doc.RootElement.TryGetProperty("id", out var idProp))
            {
                throw new InvalidOperationException("Call metadata response did not contain an 'id' property.");
            }

            // The backend may send the id as either a JSON number or a JSON string;
            // normalize to string regardless so callers have a stable serverCallId type.
            return idProp.ValueKind switch
            {
                JsonValueKind.String => idProp.GetString() ?? "",
                JsonValueKind.Number => idProp.GetRawText(),
                _ => idProp.ToString()
            };
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            Log.Warning(ex, "ApiClient.PostCallMetadataAsync failed for {ServerUrl}", serverUrl);
            throw;
        }
    }

    public async Task PostAudioAsync(string serverUrl, string token, string serverCallId, string wavFilePath, CancellationToken ct = default)
    {
        var url = CombineUrl(serverUrl, $"/api/mobile/calls/{Uri.EscapeDataString(serverCallId)}/audio");

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // FileShare.Read so a recorder still finalizing the file doesn't block us from reading it.
        await using var fileStream = new FileStream(wavFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");

        using var form = new MultipartFormDataContent
        {
            { streamContent, "audio", Path.GetFileName(wavFilePath) }
        };
        request.Content = form;

        try
        {
            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            await EnsureSuccessAsync(response, "post audio", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            Log.Warning(ex, "ApiClient.PostAudioAsync failed for {ServerUrl}, call {ServerCallId}", serverUrl, serverCallId);
            throw;
        }
    }

    public async Task PostEventAsync(string serverUrl, string token, string serverCallId, string type, DateTimeOffset at, CancellationToken ct = default)
    {
        var url = CombineUrl(serverUrl, $"/api/mobile/calls/{Uri.EscapeDataString(serverCallId)}/events");
        var payload = new { type, at };

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        try
        {
            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            await EnsureSuccessAsync(response, "post event", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            Log.Warning(ex, "ApiClient.PostEventAsync failed for {ServerUrl}, call {ServerCallId}, type {Type}", serverUrl, serverCallId, type);
            throw;
        }
    }

    public async Task PostHeartbeatAsync(string serverUrl, string token, CancellationToken ct = default)
    {
        var url = CombineUrl(serverUrl, "/api/mobile/agents/heartbeat");

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent(new { })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        try
        {
            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            await EnsureSuccessAsync(response, "post heartbeat", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            Log.Warning(ex, "ApiClient.PostHeartbeatAsync failed for {ServerUrl}", serverUrl);
            throw;
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string action, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = string.Empty;
        try
        {
            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // ignore - best effort for logging context only
        }

        Log.Warning("ApiClient: {Action} returned {StatusCode}: {Body}", action, (int)response.StatusCode, body);
        response.EnsureSuccessStatusCode();
    }

    private static StringContent JsonContent(object payload)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        return new StringContent(json, Encoding.UTF8, "application/json");
    }

    private static string CombineUrl(string serverUrl, string path)
    {
        return serverUrl.TrimEnd('/') + path;
    }
}
