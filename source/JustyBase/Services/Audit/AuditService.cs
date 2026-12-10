using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Safety;
using JustyBase.Services.Logging;
using Microsoft.Data.Sqlite;

namespace JustyBase.Services.Audit;

/// <summary>Canonical audit outcome literals.</summary>
public static class AuditOutcomes
{
    public const string Success = "Success";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string Blocked = "Blocked";
}

/// <summary>Who executed the statement (the interactive user, or an AI tool).</summary>
public static class AuditActors
{
    public const string User = "user";
    public const string Ai = "ai";
}

/// <summary>
/// One stored audit row. The SQL text itself is never stored — only its
/// fingerprint and length — so the log cannot leak query contents.
/// </summary>
public sealed record AuditEventRecord(
    long Id,
    DateTimeOffset TimestampUtc,
    string Actor,
    string ConnectionName,
    string DatabaseName,
    string Driver,
    string StatementClass,
    string Fingerprint,
    int SqlLength,
    long? DurationMs,
    string Outcome,
    long? RowsAffected,
    string? ErrorMessage,
    string CorrelationId)
{
    /// <summary>Local timestamp text for list display.</summary>
    public string LocalTimeText => TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>What a producer hands to <see cref="IAuditService.Record"/>; SQL is fingerprinted and discarded.</summary>
public sealed record AuditEventDraft(
    string Actor,
    string ConnectionName,
    string? DatabaseName,
    string? Driver,
    SqlStatementClass StatementClass,
    string? Sql,
    long? DurationMs,
    string Outcome,
    long? RowsAffected = null,
    string? ErrorMessage = null,
    string? CorrelationId = null);

/// <summary>Viewer query: free text over connection/actor/class/outcome, plus an exact correlation filter.</summary>
public sealed record AuditQueryFilter(
    string? SearchText = null,
    string? CorrelationId = null,
    int Limit = 500);

public interface IAuditService
{
    /// <summary>Raised after a record was stored (best-effort; audit failures never throw to callers).</summary>
    event EventHandler? Changed;

    void Record(AuditEventDraft draft);

    IReadOnlyList<AuditEventRecord> Query(AuditQueryFilter filter);
}

/// <summary>
/// SQLite-backed audit trail kept next to the other application data
/// (<c>audit.db</c> in the JustDataEvo folder). Writes are serialized on a lock
/// and are best-effort: a broken audit file must never fail a user query.
/// Events older than the retention window (90 days) are purged when the store
/// is created.
/// </summary>
public sealed class SqliteAuditService : IAuditService
{
    private static readonly Lazy<SqliteAuditService> SharedInstance = new(
        () => new SqliteAuditService(DefaultPath));

    /// <summary>Process-wide store used by the run pipeline. Tests construct their own instance with a temp path.</summary>
    public static SqliteAuditService Shared => SharedInstance.Value;

    public static string DefaultPath
        => Path.Combine(IGeneralApplicationData.ConfigDirectoryEvo, "audit.db");

    private readonly string _databasePath;
    private readonly Lock _sync = new();
    private bool _initialized;

    public event EventHandler? Changed;

    public SqliteAuditService(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = databasePath;
        try
        {
            EnsureInitialized();
            PurgeOlderThan(TimeSpan.FromDays(90));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            // Best-effort sidecar: a broken audit store disables auditing
            // instead of breaking the host.
            _initialized = false;
        }
    }

    public void Record(AuditEventDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        long timestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string fingerprint = ComputeFingerprint(draft.Sql);
        int sqlLength = draft.Sql?.Length ?? 0;
        string? errorMessage = Truncate(LogMessageRedactor.Redact(draft.ErrorMessage), 500);

        bool stored;
        lock (_sync)
        {
            try
            {
                if (!_initialized && !TryInitialize())
                {
                    return;
                }

                using var connection = OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO audit_events
                        (ts_ms, actor, connection_name, database_name, driver, statement_class,
                         fingerprint, sql_length, duration_ms, outcome, rows_affected, error_message, correlation_id)
                    VALUES
                        ($ts, $actor, $connection, $database, $driver, $class,
                         $fingerprint, $sqlLength, $duration, $outcome, $rows, $error, $correlation);
                    """;
                command.Parameters.AddWithValue("$ts", timestampMs);
                command.Parameters.AddWithValue("$actor", draft.Actor);
                command.Parameters.AddWithValue("$connection", draft.ConnectionName ?? string.Empty);
                command.Parameters.AddWithValue("$database", draft.DatabaseName ?? string.Empty);
                command.Parameters.AddWithValue("$driver", draft.Driver ?? string.Empty);
                command.Parameters.AddWithValue("$class", draft.StatementClass.ToString());
                command.Parameters.AddWithValue("$fingerprint", fingerprint);
                command.Parameters.AddWithValue("$sqlLength", sqlLength);
                command.Parameters.AddWithValue("$duration", (object?)draft.DurationMs ?? DBNull.Value);
                command.Parameters.AddWithValue("$outcome", draft.Outcome);
                command.Parameters.AddWithValue("$rows", (object?)draft.RowsAffected ?? DBNull.Value);
                command.Parameters.AddWithValue("$error", (object?)errorMessage ?? DBNull.Value);
                command.Parameters.AddWithValue("$correlation", draft.CorrelationId ?? string.Empty);
                command.ExecuteNonQuery();
                stored = true;
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                stored = false;
            }
        }

        if (stored)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public IReadOnlyList<AuditEventRecord> Query(AuditQueryFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        lock (_sync)
        {
            try
            {
                if (!_initialized && !TryInitialize())
                {
                    return [];
                }

                using var connection = OpenConnection();
                using var command = connection.CreateCommand();
                string like = "%" + EscapeLike(filter.SearchText?.Trim() ?? string.Empty) + "%";
                command.CommandText = """
                    SELECT id, ts_ms, actor, connection_name, database_name, driver, statement_class,
                           fingerprint, sql_length, duration_ms, outcome, rows_affected, error_message, correlation_id
                    FROM audit_events
                    WHERE ($search = '%%' OR connection_name LIKE $search ESCAPE '\'
                           OR actor LIKE $search ESCAPE '\' OR statement_class LIKE $search ESCAPE '\'
                           OR outcome LIKE $search ESCAPE '\')
                      AND ($correlation = '' OR correlation_id = $correlation)
                    ORDER BY id DESC
                    LIMIT $limit;
                    """;
                command.Parameters.AddWithValue("$search", like);
                command.Parameters.AddWithValue("$correlation", filter.CorrelationId?.Trim() ?? string.Empty);
                command.Parameters.AddWithValue("$limit", Math.Clamp(filter.Limit, 1, 5000));

                var rows = new List<AuditEventRecord>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add(new AuditEventRecord(
                        Id: reader.GetInt64(0),
                        TimestampUtc: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                        Actor: reader.GetString(2),
                        ConnectionName: reader.GetString(3),
                        DatabaseName: reader.GetString(4),
                        Driver: reader.GetString(5),
                        StatementClass: reader.GetString(6),
                        Fingerprint: reader.GetString(7),
                        SqlLength: reader.GetInt32(8),
                        DurationMs: reader.IsDBNull(9) ? null : reader.GetInt64(9),
                        Outcome: reader.GetString(10),
                        RowsAffected: reader.IsDBNull(11) ? null : reader.GetInt64(11),
                        ErrorMessage: reader.IsDBNull(12) ? null : reader.GetString(12),
                        CorrelationId: reader.GetString(13)));
                }

                return rows;
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    /// <summary>Deletes events older than <paramref name="retention"/>; returns how many rows were removed.</summary>
    public int PurgeOlderThan(TimeSpan retention)
    {
        lock (_sync)
        {
            try
            {
                if (!_initialized && !TryInitialize())
                {
                    return 0;
                }

                long cutoffMs = DateTimeOffset.UtcNow.Subtract(retention).ToUnixTimeMilliseconds();
                using var connection = OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM audit_events WHERE ts_ms < $cutoff;";
                command.Parameters.AddWithValue("$cutoff", cutoffMs);
                return command.ExecuteNonQuery();
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    /// <summary>
    /// Stable short fingerprint of a statement: whitespace-normalized SHA-256,
    /// first 16 hex characters. Identical statements fingerprint alike without
    /// storing their text.
    /// </summary>
    public static string ComputeFingerprint(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return string.Empty;
        }

        string normalized = string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }

    private bool TryInitialize()
    {
        try
        {
            EnsureInitialized();
            return _initialized;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        string? directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS audit_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts_ms INTEGER NOT NULL,
                actor TEXT NOT NULL,
                connection_name TEXT NOT NULL,
                database_name TEXT NOT NULL,
                driver TEXT NOT NULL,
                statement_class TEXT NOT NULL,
                fingerprint TEXT NOT NULL,
                sql_length INTEGER NOT NULL,
                duration_ms INTEGER,
                outcome TEXT NOT NULL,
                rows_affected INTEGER,
                error_message TEXT,
                correlation_id TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_audit_ts ON audit_events(ts_ms);
            CREATE INDEX IF NOT EXISTS idx_audit_correlation ON audit_events(correlation_id);
            """;
        command.ExecuteNonQuery();
        _initialized = true;
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection($"Data Source={_databasePath}");
        connection.Open();
        return connection;
    }

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength] + "…";
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AuditEventRecord))]
internal partial class AuditJsonContext : JsonSerializerContext
{
}
