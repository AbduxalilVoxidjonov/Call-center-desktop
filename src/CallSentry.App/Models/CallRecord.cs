namespace CallSentry.App.Models;

/// <summary>
/// A single call's full lifecycle record — mirrors the Android app's call log entry shape
/// so the REST payloads sent to the (unchanged) CRM backend match exactly.
/// </summary>
public class CallRecord
{
    /// <summary>Local primary key (SQLite rowid), 0 until inserted.</summary>
    public long Id { get; set; }

    /// <summary>Stable local identifier assigned at call start, independent of DB id.</summary>
    public string LocalId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>Id assigned by the backend after POST /api/mobile/calls; null until synced.</summary>
    public string? ServerCallId { get; set; }

    public CallDirection Direction { get; set; }
    public string RemoteNumber { get; set; } = "";
    public string? ContactName { get; set; }

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public int DurationSec { get; set; }

    public string? RecordingPath { get; set; }

    public SyncStatus SyncStatus { get; set; } = SyncStatus.Pending;

    /// <summary>Transient in-memory state; not persisted as a column, used by UI/live tracking.</summary>
    public CallLifecycleState State { get; set; } = CallLifecycleState.Idle;

    public string DisplayName => string.IsNullOrWhiteSpace(ContactName) ? RemoteNumber : ContactName!;
}
