namespace CallSentry.App.Models;

/// <summary>
/// One durable unit of work waiting to reach the backend (metadata, audio upload,
/// or a lifecycle event). Persisted in SQLite so nothing is lost across restarts
/// or while the network is down.
/// </summary>
public class OutboxItem
{
    public long Id { get; set; }

    /// <summary>"metadata" | "audio" | "event"</summary>
    public string Type { get; set; } = "";

    /// <summary>Call this item belongs to (CallRecord.LocalId).</summary>
    public string CallLocalId { get; set; } = "";

    /// <summary>JSON-encoded payload specific to Type (see OfflineQueueService for shape per type).</summary>
    public string PayloadJson { get; set; } = "";

    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
