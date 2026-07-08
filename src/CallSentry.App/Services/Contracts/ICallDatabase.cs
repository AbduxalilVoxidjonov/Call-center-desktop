using CallSentry.App.Models;

namespace CallSentry.App.Services.Contracts;

/// <summary>
/// SQLite-backed local storage for call history (shown in the History screen) and the
/// offline outbox (durable retry queue for metadata/audio/event uploads).
/// Database file lives under %LOCALAPPDATA%\CallSentry\callsentry.db.
/// </summary>
public interface ICallDatabase
{
    Task InitializeAsync();

    Task<long> InsertCallAsync(CallRecord call);
    Task UpdateCallAsync(CallRecord call);
    Task<CallRecord?> GetCallByLocalIdAsync(string localId);

    /// <summary>Newest-first, optionally filtered by date range and a free-text search over number/contact name.</summary>
    Task<List<CallRecord>> GetHistoryAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, string? searchText = null, int limit = 500);

    Task<long> EnqueueOutboxAsync(OutboxItem item);
    Task<List<OutboxItem>> GetDueOutboxAsync(DateTimeOffset now, int limit = 50);
    Task MarkOutboxDoneAsync(long outboxId);
    Task MarkOutboxFailedAsync(long outboxId, DateTimeOffset nextAttemptAt);
    Task<int> GetPendingOutboxCountAsync();
}
