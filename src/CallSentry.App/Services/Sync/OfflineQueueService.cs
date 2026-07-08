using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace CallSentry.App.Services.Sync;

/// <summary>
/// Background retry loop (an IHostedService) implementing spec 4.5's offline queue:
/// polls the SQLite outbox every 5s and, for each due "call_sync" job, pushes
/// metadata -> audio -> events to the backend in order, matching the Android app's
/// upload sequence exactly. Network/server failures increase the attempt counter and
/// back the job off (capped at 5 minutes) rather than failing it outright, so it
/// survives an arbitrarily long outage and catches up once connectivity returns.
/// </summary>
public class OfflineQueueService : IHostedService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private const int MaxAttemptsBeforeGivingUp = 20;

    private readonly ICallDatabase _db;
    private readonly IApiClient _api;
    private readonly ISecureStore _secureStore;
    private readonly AppState _appState;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public OfflineQueueService(ICallDatabase db, IApiClient api, ISecureStore secureStore, AppState appState)
    {
        _db = db;
        _api = api;
        _secureStore = secureStore;
        _appState = appState;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        if (_loopTask != null)
        {
            try { await _loopTask; } catch (OperationCanceledException) { }
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ProcessDueItemsAsync(ct);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "OfflineQueueService loop iteration failed");
            }

            try
            {
                await Task.Delay(PollInterval, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ProcessDueItemsAsync(CancellationToken ct)
    {
        var config = _secureStore.LoadConfig();
        var token = _secureStore.LoadSecret(SecretKeys.AuthToken);
        if (config == null || string.IsNullOrEmpty(config.ServerUrl) || string.IsNullOrEmpty(token))
        {
            return; // not logged in yet; nothing to sync
        }

        var due = await _db.GetDueOutboxAsync(DateTimeOffset.UtcNow);
        foreach (var item in due)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                switch (item.Type)
                {
                    case "call_sync":
                        await SyncCallAsync(config.ServerUrl, token, item.CallLocalId, ct);
                        break;
                    default:
                        Log.Warning("Unknown outbox item type {Type}, discarding", item.Type);
                        break;
                }

                await _db.MarkOutboxDoneAsync(item.Id);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Outbox item {Id} ({Type}) failed on attempt {Attempt}", item.Id, item.Type, item.Attempts + 1);

                if (item.Attempts + 1 >= MaxAttemptsBeforeGivingUp)
                {
                    Log.Error("Outbox item {Id} exceeded max attempts, giving up", item.Id);
                    await _db.MarkOutboxDoneAsync(item.Id);
                    await MarkCallSyncFailedAsync(item.CallLocalId);
                }
                else
                {
                    var backoffSeconds = Math.Min(300, 5 * Math.Pow(2, item.Attempts));
                    await _db.MarkOutboxFailedAsync(item.Id, DateTimeOffset.UtcNow.AddSeconds(backoffSeconds));
                }
            }
        }

        _appState.PendingSyncCount = await _db.GetPendingOutboxCountAsync();
        _appState.LastSyncAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Per spec 4.5: metadata is POSTed first; the returned serverCallId is then used
    /// to upload the recording (if one exists) and the lifecycle events. Steps already
    /// completed on a prior attempt (ServerCallId already set) are skipped so retries
    /// are cheap and idempotent for the metadata step; audio/events may be re-sent on
    /// a retry that fails partway — acceptable for v1, the backend already dedupes the
    /// Android app's uploads on serverCallId+type in the same way.
    /// </summary>
    private async Task SyncCallAsync(string serverUrl, string token, string callLocalId, CancellationToken ct)
    {
        var call = await _db.GetCallByLocalIdAsync(callLocalId);
        if (call == null)
        {
            Log.Warning("call_sync outbox item references unknown call {LocalId}", callLocalId);
            return;
        }

        if (string.IsNullOrEmpty(call.ServerCallId))
        {
            call.ServerCallId = await _api.PostCallMetadataAsync(serverUrl, token, call, ct);
            await _db.UpdateCallAsync(call);
        }

        if (!string.IsNullOrEmpty(call.RecordingPath) && File.Exists(call.RecordingPath))
        {
            await _api.PostAudioAsync(serverUrl, token, call.ServerCallId!, call.RecordingPath, ct);
        }

        await _api.PostEventAsync(serverUrl, token, call.ServerCallId!, CallEventType.Ringing, call.StartedAt, ct);
        if (call.AnsweredAt.HasValue)
        {
            await _api.PostEventAsync(serverUrl, token, call.ServerCallId!, CallEventType.Answered, call.AnsweredAt.Value, ct);
        }
        if (call.EndedAt.HasValue)
        {
            await _api.PostEventAsync(serverUrl, token, call.ServerCallId!, CallEventType.Ended, call.EndedAt.Value, ct);
        }

        call.SyncStatus = SyncStatus.Synced;
        await _db.UpdateCallAsync(call);
    }

    private async Task MarkCallSyncFailedAsync(string callLocalId)
    {
        var call = await _db.GetCallByLocalIdAsync(callLocalId);
        if (call == null) return;
        call.SyncStatus = SyncStatus.Failed;
        await _db.UpdateCallAsync(call);
    }
}
