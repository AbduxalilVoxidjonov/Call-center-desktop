using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;
using Serilog;

namespace CallSentry.App.Services.Sync;

/// <summary>
/// Bridges SIP call lifecycle events to local persistence + the offline outbox.
/// Subscribes to ISipGatewayService.CallStateChanged and:
///   - Ringing/Dialing (first sighting): insert a row so History shows in-progress calls.
///   - InCall: update AnsweredAt.
///   - Ended: update final fields and enqueue a "call_sync" outbox job that
///     OfflineQueueService will process (metadata -> audio -> events, per spec 4.5:
///     metadata is POSTed first, then audio/events using the returned serverCallId).
/// </summary>
public class CallSyncOrchestrator
{
    private readonly ICallDatabase _db;
    private readonly ISipGatewayService _sip;
    private readonly AppState _appState;
    private readonly HashSet<string> _seenLocalIds = new();

    public CallSyncOrchestrator(ICallDatabase db, ISipGatewayService sip, AppState appState)
    {
        _db = db;
        _sip = sip;
        _appState = appState;
        _sip.CallStateChanged += OnCallStateChanged;
    }

    private async void OnCallStateChanged(CallRecord call)
    {
        try
        {
            switch (call.State)
            {
                case CallLifecycleState.Ringing:
                case CallLifecycleState.Dialing:
                    if (_seenLocalIds.Add(call.LocalId))
                    {
                        await _db.InsertCallAsync(call);
                    }
                    _appState.CurrentCall = call;
                    break;

                case CallLifecycleState.InCall:
                    await _db.UpdateCallAsync(call);
                    _appState.CurrentCall = call;
                    break;

                case CallLifecycleState.Ended:
                    await _db.UpdateCallAsync(call);
                    await _db.EnqueueOutboxAsync(new OutboxItem
                    {
                        Type = "call_sync",
                        CallLocalId = call.LocalId,
                        PayloadJson = "{}",
                        NextAttemptAt = DateTimeOffset.UtcNow
                    });
                    _seenLocalIds.Remove(call.LocalId);
                    _appState.CurrentCall = null;
                    _appState.TotalCallsToday++;
                    _appState.PendingSyncCount = await _db.GetPendingOutboxCountAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "CallSyncOrchestrator failed to persist call state for {LocalId}", call.LocalId);
        }
    }
}
