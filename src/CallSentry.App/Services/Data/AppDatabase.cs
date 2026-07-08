using System.Globalization;
using System.IO;
using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;
using Microsoft.Data.Sqlite;
using Serilog;

namespace CallSentry.App.Services.Data;

/// <summary>
/// SQLite-backed local storage for call history and the offline outbox.
/// Database file lives under %LOCALAPPDATA%\CallSentry\callsentry.db.
/// Opens a fresh <see cref="SqliteConnection"/> per call — connections are cheap in
/// Microsoft.Data.Sqlite, so no pooling/caching is required.
/// </summary>
public class AppDatabase : ICallDatabase
{
    private readonly string _dbPath;
    private readonly string _connectionString;

    public AppDatabase()
    {
        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CallSentry");

        Directory.CreateDirectory(dataDirectory);

        _dbPath = Path.Combine(dataDirectory, "callsentry.db");
        _connectionString = $"Data Source={_dbPath}";
    }

    public async Task InitializeAsync()
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS CallHistory (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    LocalId TEXT UNIQUE NOT NULL,
                    ServerCallId TEXT,
                    Direction TEXT NOT NULL,
                    RemoteNumber TEXT NOT NULL,
                    ContactName TEXT,
                    StartedAt TEXT NOT NULL,
                    AnsweredAt TEXT,
                    EndedAt TEXT,
                    DurationSec INTEGER NOT NULL DEFAULT 0,
                    RecordingPath TEXT,
                    SyncStatus TEXT NOT NULL DEFAULT 'Pending'
                );
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS Outbox (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Type TEXT NOT NULL,
                    CallLocalId TEXT NOT NULL,
                    PayloadJson TEXT NOT NULL,
                    Attempts INTEGER NOT NULL DEFAULT 0,
                    NextAttemptAt TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_outbox_next ON Outbox(NextAttemptAt);";
            await cmd.ExecuteNonQueryAsync();
        }

        Log.Information("AppDatabase: initialized at {Path}", _dbPath);
    }

    public async Task<long> InsertCallAsync(CallRecord call)
    {
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO CallHistory
                    (LocalId, ServerCallId, Direction, RemoteNumber, ContactName, StartedAt, AnsweredAt, EndedAt, DurationSec, RecordingPath, SyncStatus)
                VALUES
                    (@LocalId, @ServerCallId, @Direction, @RemoteNumber, @ContactName, @StartedAt, @AnsweredAt, @EndedAt, @DurationSec, @RecordingPath, @SyncStatus);
                SELECT last_insert_rowid();
                """;

            AddCallParameters(cmd, call);

            var result = await cmd.ExecuteScalarAsync();
            var newId = Convert.ToInt64(result);
            call.Id = newId;
            return newId;
        }
        catch (SqliteException ex)
        {
            Log.Error(ex, "AppDatabase: failed to insert call {LocalId}", call.LocalId);
            throw;
        }
    }

    public async Task UpdateCallAsync(CallRecord call)
    {
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE CallHistory
                SET ServerCallId = @ServerCallId,
                    Direction = @Direction,
                    RemoteNumber = @RemoteNumber,
                    ContactName = @ContactName,
                    StartedAt = @StartedAt,
                    AnsweredAt = @AnsweredAt,
                    EndedAt = @EndedAt,
                    DurationSec = @DurationSec,
                    RecordingPath = @RecordingPath,
                    SyncStatus = @SyncStatus
                WHERE LocalId = @LocalId;
                """;

            AddCallParameters(cmd, call);

            await cmd.ExecuteNonQueryAsync();
        }
        catch (SqliteException ex)
        {
            Log.Error(ex, "AppDatabase: failed to update call {LocalId}", call.LocalId);
            throw;
        }
    }

    public async Task<CallRecord?> GetCallByLocalIdAsync(string localId)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM CallHistory WHERE LocalId = @LocalId LIMIT 1;";
        cmd.Parameters.AddWithValue("@LocalId", localId);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
        {
            return ReadCallRecord(reader);
        }

        return null;
    }

    public async Task<List<CallRecord>> GetHistoryAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, string? searchText = null, int limit = 500)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();

        var whereClauses = new List<string>();

        if (from.HasValue)
        {
            whereClauses.Add("StartedAt >= @From");
            cmd.Parameters.AddWithValue("@From", from.Value.ToString("o"));
        }

        if (to.HasValue)
        {
            whereClauses.Add("StartedAt <= @To");
            cmd.Parameters.AddWithValue("@To", to.Value.ToString("o"));
        }

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            whereClauses.Add("(RemoteNumber LIKE @Search OR ContactName LIKE @Search)");
            cmd.Parameters.AddWithValue("@Search", $"%{searchText}%");
        }

        var whereSql = whereClauses.Count > 0 ? "WHERE " + string.Join(" AND ", whereClauses) : "";

        cmd.CommandText = $"""
            SELECT * FROM CallHistory
            {whereSql}
            ORDER BY StartedAt DESC
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Limit", limit);

        var results = new List<CallRecord>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(ReadCallRecord(reader));
        }

        return results;
    }

    public async Task<long> EnqueueOutboxAsync(OutboxItem item)
    {
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Outbox
                    (Type, CallLocalId, PayloadJson, Attempts, NextAttemptAt, CreatedAt)
                VALUES
                    (@Type, @CallLocalId, @PayloadJson, @Attempts, @NextAttemptAt, @CreatedAt);
                SELECT last_insert_rowid();
                """;

            cmd.Parameters.AddWithValue("@Type", item.Type);
            cmd.Parameters.AddWithValue("@CallLocalId", item.CallLocalId);
            cmd.Parameters.AddWithValue("@PayloadJson", item.PayloadJson);
            cmd.Parameters.AddWithValue("@Attempts", item.Attempts);
            cmd.Parameters.AddWithValue("@NextAttemptAt", item.NextAttemptAt.ToString("o"));
            cmd.Parameters.AddWithValue("@CreatedAt", item.CreatedAt.ToString("o"));

            var result = await cmd.ExecuteScalarAsync();
            var newId = Convert.ToInt64(result);
            item.Id = newId;
            return newId;
        }
        catch (SqliteException ex)
        {
            Log.Error(ex, "AppDatabase: failed to enqueue outbox item for call {CallLocalId}", item.CallLocalId);
            throw;
        }
    }

    public async Task<List<OutboxItem>> GetDueOutboxAsync(DateTimeOffset now, int limit = 50)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM Outbox
            WHERE NextAttemptAt <= @Now
            ORDER BY NextAttemptAt
            LIMIT @Limit;
            """;
        cmd.Parameters.AddWithValue("@Now", now.ToString("o"));
        cmd.Parameters.AddWithValue("@Limit", limit);

        var results = new List<OutboxItem>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(ReadOutboxItem(reader));
        }

        return results;
    }

    public async Task MarkOutboxDoneAsync(long outboxId)
    {
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM Outbox WHERE Id = @Id;";
            cmd.Parameters.AddWithValue("@Id", outboxId);

            await cmd.ExecuteNonQueryAsync();
        }
        catch (SqliteException ex)
        {
            Log.Error(ex, "AppDatabase: failed to mark outbox item {Id} done", outboxId);
            throw;
        }
    }

    public async Task MarkOutboxFailedAsync(long outboxId, DateTimeOffset nextAttemptAt)
    {
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE Outbox
                SET Attempts = Attempts + 1,
                    NextAttemptAt = @NextAttemptAt
                WHERE Id = @Id;
                """;
            cmd.Parameters.AddWithValue("@Id", outboxId);
            cmd.Parameters.AddWithValue("@NextAttemptAt", nextAttemptAt.ToString("o"));

            await cmd.ExecuteNonQueryAsync();
        }
        catch (SqliteException ex)
        {
            Log.Error(ex, "AppDatabase: failed to mark outbox item {Id} failed", outboxId);
            throw;
        }
    }

    public async Task<int> GetPendingOutboxCountAsync()
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Outbox;";

        var result = await cmd.ExecuteScalarAsync();
        return Convert.ToInt32(result);
    }

    private static void AddCallParameters(SqliteCommand cmd, CallRecord call)
    {
        cmd.Parameters.AddWithValue("@LocalId", call.LocalId);
        cmd.Parameters.AddWithValue("@ServerCallId", (object?)call.ServerCallId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Direction", call.Direction.ToString());
        cmd.Parameters.AddWithValue("@RemoteNumber", call.RemoteNumber);
        cmd.Parameters.AddWithValue("@ContactName", (object?)call.ContactName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@StartedAt", call.StartedAt.ToString("o"));
        cmd.Parameters.AddWithValue("@AnsweredAt", call.AnsweredAt.HasValue ? call.AnsweredAt.Value.ToString("o") : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@EndedAt", call.EndedAt.HasValue ? call.EndedAt.Value.ToString("o") : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@DurationSec", call.DurationSec);
        cmd.Parameters.AddWithValue("@RecordingPath", (object?)call.RecordingPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@SyncStatus", call.SyncStatus.ToString());
    }

    private static CallRecord ReadCallRecord(SqliteDataReader reader)
    {
        return new CallRecord
        {
            Id = reader.GetInt64(reader.GetOrdinal("Id")),
            LocalId = reader.GetString(reader.GetOrdinal("LocalId")),
            ServerCallId = GetNullableString(reader, "ServerCallId"),
            Direction = Enum.Parse<CallDirection>(reader.GetString(reader.GetOrdinal("Direction"))),
            RemoteNumber = reader.GetString(reader.GetOrdinal("RemoteNumber")),
            ContactName = GetNullableString(reader, "ContactName"),
            StartedAt = ParseDateTimeOffset(reader.GetString(reader.GetOrdinal("StartedAt")))!.Value,
            AnsweredAt = ParseNullableDateTimeOffset(reader, "AnsweredAt"),
            EndedAt = ParseNullableDateTimeOffset(reader, "EndedAt"),
            DurationSec = reader.GetInt32(reader.GetOrdinal("DurationSec")),
            RecordingPath = GetNullableString(reader, "RecordingPath"),
            SyncStatus = Enum.Parse<SyncStatus>(reader.GetString(reader.GetOrdinal("SyncStatus")))
        };
    }

    private static OutboxItem ReadOutboxItem(SqliteDataReader reader)
    {
        return new OutboxItem
        {
            Id = reader.GetInt64(reader.GetOrdinal("Id")),
            Type = reader.GetString(reader.GetOrdinal("Type")),
            CallLocalId = reader.GetString(reader.GetOrdinal("CallLocalId")),
            PayloadJson = reader.GetString(reader.GetOrdinal("PayloadJson")),
            Attempts = reader.GetInt32(reader.GetOrdinal("Attempts")),
            NextAttemptAt = ParseDateTimeOffset(reader.GetString(reader.GetOrdinal("NextAttemptAt")))!.Value,
            CreatedAt = ParseDateTimeOffset(reader.GetString(reader.GetOrdinal("CreatedAt")))!.Value
        };
    }

    private static string? GetNullableString(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static DateTimeOffset? ParseNullableDateTimeOffset(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return ParseDateTimeOffset(reader.GetString(ordinal));
    }

    private static DateTimeOffset? ParseDateTimeOffset(string value)
    {
        return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }
}
