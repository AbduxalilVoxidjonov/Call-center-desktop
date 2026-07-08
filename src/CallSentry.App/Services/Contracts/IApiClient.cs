using CallSentry.App.Models;

namespace CallSentry.App.Services.Contracts;

/// <summary>
/// REST client for the fixed, unchanged CRM backend contract (same endpoints the
/// Android app uses under /api/mobile/*). All methods throw on non-2xx / network
/// failure so callers (OfflineQueueService) can decide to retry.
/// </summary>
public interface IApiClient
{
    Task<LoginResult> LoginAsync(string serverUrl, string login, string password, CancellationToken ct = default);

    /// <summary>POST /api/mobile/calls — returns the backend-assigned serverCallId.</summary>
    Task<string> PostCallMetadataAsync(string serverUrl, string token, CallRecord call, CancellationToken ct = default);

    /// <summary>POST /api/mobile/calls/{serverCallId}/audio — multipart/form-data upload of the WAV file.</summary>
    Task PostAudioAsync(string serverUrl, string token, string serverCallId, string wavFilePath, CancellationToken ct = default);

    /// <summary>POST /api/mobile/calls/{serverCallId}/events — type is one of CallEventType.*</summary>
    Task PostEventAsync(string serverUrl, string token, string serverCallId, string type, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>POST /api/mobile/agents/heartbeat</summary>
    Task PostHeartbeatAsync(string serverUrl, string token, CancellationToken ct = default);
}
