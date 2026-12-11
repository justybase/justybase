using JustyBase.Common.Contracts;
using JustyBase.NetezzaCatalogSql;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.Services.Documents;

namespace JustyBase.Services;

public sealed class NetezzaSessionInfo
{
    public long SessionId { get; init; }
    public string UserName { get; init; } = "";
    public string Database { get; init; } = "";
    public string Status { get; init; } = "";
    public string Command { get; init; } = "";
    public string IpAddress { get; init; } = "";
    public string SqlPreview { get; init; } = "";
    public string KillSql { get; init; } = "";
    /// <summary>Engine-specific name for terminating this session.</summary>
    public string TerminationLabel { get; init; } = "Drop session";
    /// <summary>Statement cancelling only the running SQL (Oracle); empty when unsupported.</summary>
    public string CancelSql { get; init; } = "";
    public bool CanCancel => !string.IsNullOrWhiteSpace(CancelSql);
}

public sealed class NetezzaSkewSlice
{
    public long DataSliceId { get; init; }
    public long RowCount { get; init; }
}

public sealed class NetezzaSkewResult
{
    public string QualifiedTable { get; init; } = "";
    public IReadOnlyList<NetezzaSkewSlice> Slices { get; init; } = [];
    public long MinRows { get; init; }
    public long MaxRows { get; init; }
    public long TotalRows { get; init; }
    public double SkewRatio { get; init; }
    public string Summary { get; init; } = "";
}

/// <summary>
/// Netezza session list / kill and table skew queries (Lite sessionMonitor + Legacy _V_SESSION patterns).
/// </summary>
public sealed class NetezzaSessionMonitorService
{
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly ISimpleLogger _logger;
    private readonly IDatabaseServiceResolver _databaseServiceResolver;

    public NetezzaSessionMonitorService(
        IGeneralApplicationData generalApplicationData,
        ISimpleLogger logger,
        IDatabaseServiceResolver databaseServiceResolver)
    {
        _generalApplicationData = generalApplicationData;
        _logger = logger;
        _databaseServiceResolver = databaseServiceResolver;
    }

    public static string BuildSessionSnapshotSql() => NetezzaSystemSql.SessionMonitorSnapshotSql;

    /// <summary>
    /// Db2 LUW connections visible in the current database. The monitor's own
    /// short-lived connection is filtered out by application handle.
    /// </summary>
    public static string BuildDb2SessionSnapshotSql() => """
        SELECT C.APPLICATION_HANDLE
             , C.CLIENT_PID
             , TRIM(C.SESSION_AUTH_ID)
             , TRIM(C.APPLICATION_NAME)
             , VARCHAR(C.CONNECTION_START_TIME)
             , TRIM(C.WORKLOAD_OCCURRENCE_STATE)
             , TRIM(C.CLIENT_APPLNAME)
             , TRIM(C.CLIENT_IPADDR)
             , TRIM(C.CLIENT_USERID)
          FROM TABLE(SYSPROC.MON_GET_CONNECTION(CAST(NULL AS BIGINT), -2)) AS C
         WHERE C.APPLICATION_HANDLE <> SYSPROC.MON_GET_APPLICATION_HANDLE()
         ORDER BY C.CONNECTION_START_TIME DESC
         FETCH FIRST 1000 ROWS ONLY
        """;

    public static string BuildDb2CurrentApplicationHandleSql()
        => "VALUES SYSPROC.MON_GET_APPLICATION_HANDLE()";

    /// <summary>
    /// Oracle sessions visible in V$SESSION (excluding the monitor's own
    /// session). SERIAL# is carried into the kill/cancel SQL built per row.
    /// </summary>
    public static string BuildOracleSessionSnapshotSql() => """
        SELECT s.SID
             , s.SERIAL#
             , s.USERNAME
             , NVL(SYS_CONTEXT('USERENV', 'CON_NAME'), SYS_CONTEXT('USERENV', 'DB_NAME'))
             , s.STATUS
             , TO_CHAR(s.LOGON_TIME, 'YYYY-MM-DD HH24:MI:SS')
             , COALESCE(s.MODULE, s.PROGRAM, '')
             , SUBSTR(COALESCE(q.SQL_TEXT, s.EVENT, ''), 1, 200)
             , s.MACHINE
             , s.OSUSER
          FROM V$SESSION s
          LEFT JOIN V$SQL q ON q.SQL_ID = s.SQL_ID
         WHERE s.TYPE <> 'BACKGROUND'
           AND s.USERNAME IS NOT NULL
           AND s.SID <> SYS_CONTEXT('USERENV', 'SID')
         ORDER BY s.LOGON_TIME DESC
        """;

    /// <summary>
    /// Deferred kill (no IMMEDIATE): with the managed driver, IMMEDIATE also
    /// tears down the calling connection.
    /// </summary>
    public static string BuildOracleKillSessionSql(long sessionId, long serialNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sessionId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(serialNumber);
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"ALTER SYSTEM KILL SESSION '{sessionId},{serialNumber}'");
    }

    /// <summary>Cancel the SQL currently running in the session (Oracle 18c+).</summary>
    public static string BuildOracleCancelSessionSql(long sessionId, long serialNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sessionId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(serialNumber);
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"ALTER SYSTEM CANCEL SQL '{sessionId},{serialNumber}'");
    }

    /// <summary>
    /// FORCE APPLICATION via ADMIN_CMD. This ends the whole connection, not a
    /// single statement; Db2 requires SYSADM, SYSCTRL or SYSMAINT authority.
    /// </summary>
    public static string BuildDb2ForceApplicationSql(long applicationHandle)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(applicationHandle);
        return $"CALL SYSPROC.ADMIN_CMD('force application ( {applicationHandle} ) MODE ASYNC')";
    }

    public static string BuildSkewSnapshotSql(string qualifiedTable) =>
        NetezzaSystemSql.GetTableSkewByDatasliceSql(qualifiedTable);

    public async Task<IReadOnlyList<NetezzaSessionInfo>> GetSessionsAsync(string connectionName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionName))
        {
            return [];
        }

        var db = _databaseServiceResolver.GetDatabaseService(_generalApplicationData, connectionName);
        if (db is null)
        {
            return [];
        }

        return db.DatabaseType switch
        {
            DatabaseTypeEnum.DB2 => await GetDb2SessionsAsync(db, cancellationToken).ConfigureAwait(false),
            DatabaseTypeEnum.Oracle => await GetOracleSessionsAsync(db, cancellationToken).ConfigureAwait(false),
            _ => await GetNetezzaSessionsAsync(db, cancellationToken).ConfigureAwait(false),
        };
    }

    private static async Task<IReadOnlyList<NetezzaSessionInfo>> GetNetezzaSessionsAsync(
        IDatabaseService db,
        CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            var list = new List<NetezzaSessionInfo>();
            using var con = db.GetConnection(null);
            con.Open();
            using var cmd = db.CreateCommandFromConnection(con);
            cmd.CommandText = BuildSessionSnapshotSql();
            cmd.CommandTimeout = 60;
            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                long sessionId = Convert.ToInt64(rdr.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
                list.Add(new NetezzaSessionInfo
                {
                    SessionId = sessionId,
                    UserName = rdr.IsDBNull(1) ? "" : Convert.ToString(rdr.GetValue(1), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    Database = rdr.IsDBNull(2) ? "" : Convert.ToString(rdr.GetValue(2), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    Status = rdr.IsDBNull(3) ? "" : Convert.ToString(rdr.GetValue(3), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    Command = rdr.IsDBNull(4) ? "" : Convert.ToString(rdr.GetValue(4), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    IpAddress = rdr.IsDBNull(5) ? "" : Convert.ToString(rdr.GetValue(5), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    SqlPreview = rdr.IsDBNull(6) ? "" : Convert.ToString(rdr.GetValue(6), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    KillSql = $"{NetezzaSystemSql.GetDropSessionSql(sessionId)};",
                    TerminationLabel = "Drop session",
                });
            }

            return (IReadOnlyList<NetezzaSessionInfo>)list;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<NetezzaSessionInfo>> GetDb2SessionsAsync(
        IDatabaseService db,
        CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            var list = new List<NetezzaSessionInfo>();
            using var con = db.GetConnection(null);
            con.Open();
            using var cmd = db.CreateCommandFromConnection(con);
            cmd.CommandText = BuildDb2SessionSnapshotSql();
            cmd.CommandTimeout = 60;
            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                long applicationHandle = Convert.ToInt64(rdr.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
                string clientApplication = rdr.IsDBNull(6)
                    ? ""
                    : Convert.ToString(rdr.GetValue(6), System.Globalization.CultureInfo.InvariantCulture) ?? "";
                list.Add(new NetezzaSessionInfo
                {
                    SessionId = applicationHandle,
                    UserName = rdr.IsDBNull(2) ? "" : Convert.ToString(rdr.GetValue(2), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    Database = db.Database,
                    Status = rdr.IsDBNull(5) ? "" : Convert.ToString(rdr.GetValue(5), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    Command = string.IsNullOrWhiteSpace(clientApplication)
                        ? (rdr.IsDBNull(3) ? "" : Convert.ToString(rdr.GetValue(3), System.Globalization.CultureInfo.InvariantCulture) ?? "")
                        : clientApplication,
                    IpAddress = rdr.IsDBNull(7) ? "" : Convert.ToString(rdr.GetValue(7), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    SqlPreview = rdr.IsDBNull(8) ? "" : Convert.ToString(rdr.GetValue(8), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    KillSql = BuildDb2ForceApplicationSql(applicationHandle),
                    TerminationLabel = "Force application",
                });
            }

            return (IReadOnlyList<NetezzaSessionInfo>)list;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<NetezzaSessionInfo>> GetOracleSessionsAsync(
        IDatabaseService db,
        CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            var list = new List<NetezzaSessionInfo>();
            using var con = db.GetConnection(null);
            con.Open();
            using var cmd = db.CreateCommandFromConnection(con);
            cmd.CommandText = BuildOracleSessionSnapshotSql();
            cmd.CommandTimeout = 60;
            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                long sessionId = Convert.ToInt64(rdr.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
                long serialNumber = rdr.IsDBNull(1)
                    ? 0
                    : Convert.ToInt64(rdr.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                list.Add(new NetezzaSessionInfo
                {
                    SessionId = sessionId,
                    UserName = rdr.IsDBNull(2) ? "" : Convert.ToString(rdr.GetValue(2), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    Database = rdr.IsDBNull(3) ? "" : Convert.ToString(rdr.GetValue(3), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    Status = rdr.IsDBNull(4) ? "" : Convert.ToString(rdr.GetValue(4), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    Command = rdr.IsDBNull(6) ? "" : Convert.ToString(rdr.GetValue(6), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    IpAddress = rdr.IsDBNull(8) ? "" : Convert.ToString(rdr.GetValue(8), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    SqlPreview = rdr.IsDBNull(7) ? "" : Convert.ToString(rdr.GetValue(7), System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    KillSql = BuildOracleKillSessionSql(sessionId, serialNumber),
                    CancelSql = BuildOracleCancelSessionSql(sessionId, serialNumber),
                    TerminationLabel = "Kill session",
                });
            }

            return (IReadOnlyList<NetezzaSessionInfo>)list;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task KillSessionAsync(string connectionName, long sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sessionId);

        var db = _databaseServiceResolver.GetDatabaseService(_generalApplicationData, connectionName);
        if (db is null)
        {
            throw new InvalidOperationException($"Connection '{connectionName}' is not available.");
        }

        if (db.DatabaseType == DatabaseTypeEnum.DB2)
        {
            await Task.Run(() => ForceDb2Application(db, sessionId), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (db.DatabaseType == DatabaseTypeEnum.Oracle)
        {
            await Task.Run(() => KillOracleSession(db, sessionId), cancellationToken).ConfigureAwait(false);
            return;
        }

        await Task.Run(() =>
        {
            using var con = db.GetConnection(null);
            con.Open();
            using var cmd = db.CreateCommandFromConnection(con);
            cmd.CommandText = NetezzaSystemSql.GetDropSessionSql(sessionId);
            cmd.CommandTimeout = 30;
            cmd.ExecuteNonQuery();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Kills using the kill SQL captured in the session snapshot (Oracle carries SID+SERIAL# there).</summary>
    public async Task KillSessionAsync(string connectionName, NetezzaSessionInfo session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var db = _databaseServiceResolver.GetDatabaseService(_generalApplicationData, connectionName);
        if (db is null)
        {
            throw new InvalidOperationException($"Connection '{connectionName}' is not available.");
        }

        if (db.DatabaseType == DatabaseTypeEnum.Oracle)
        {
            if (string.IsNullOrWhiteSpace(session.KillSql))
            {
                throw new InvalidOperationException("This Oracle session snapshot carries no kill statement.");
            }

            await Task.Run(() => ExecuteOracleSessionSql(db, session.KillSql, session.SessionId, "kill"), cancellationToken).ConfigureAwait(false);
            return;
        }

        await KillSessionAsync(connectionName, session.SessionId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cancels only the running SQL of an Oracle session, leaving the session itself alive.</summary>
    public async Task CancelSessionAsync(string connectionName, NetezzaSessionInfo session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (string.IsNullOrWhiteSpace(session.CancelSql))
        {
            throw new InvalidOperationException("This session does not support SQL cancellation.");
        }

        var db = _databaseServiceResolver.GetDatabaseService(_generalApplicationData, connectionName);
        if (db is null)
        {
            throw new InvalidOperationException($"Connection '{connectionName}' is not available.");
        }

        if (db.DatabaseType != DatabaseTypeEnum.Oracle)
        {
            throw new InvalidOperationException("SQL cancellation is currently supported only for Oracle sessions.");
        }

        await Task.Run(() => ExecuteOracleSessionSql(db, session.CancelSql, session.SessionId, "cancel"), cancellationToken).ConfigureAwait(false);
    }

    private static void KillOracleSession(IDatabaseService db, long sessionId)
    {
        using var con = db.GetConnection(null);
        con.Open();
        long serialNumber;
        using (var lookup = db.CreateCommandFromConnection(con))
        {
            lookup.CommandText = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"SELECT SERIAL# FROM V$SESSION WHERE SID = {sessionId}");
            lookup.CommandTimeout = 30;
            object? serial = lookup.ExecuteScalar();
            if (serial is null or DBNull)
            {
                throw new InvalidOperationException($"Oracle session {sessionId} was not found in V$SESSION.");
            }

            serialNumber = Convert.ToInt64(serial, System.Globalization.CultureInfo.InvariantCulture);
        }

        ExecuteOracleSessionSql(db, BuildOracleKillSessionSql(sessionId, serialNumber), sessionId, "kill", con);
    }

    private static void ExecuteOracleSessionSql(IDatabaseService db, string sql, long targetSessionId, string action)
    {
        using var con = db.GetConnection(null);
        con.Open();
        ExecuteOracleSessionSql(db, sql, targetSessionId, action, con);
    }

    private static void ExecuteOracleSessionSql(IDatabaseService db, string sql, long targetSessionId, string action, System.Data.Common.DbConnection con)
    {
        using (var own = db.CreateCommandFromConnection(con))
        {
            own.CommandText = "SELECT SYS_CONTEXT('USERENV', 'SID') FROM DUAL";
            own.CommandTimeout = 30;
            object? ownSid = own.ExecuteScalar();
            if (ownSid is not null and not DBNull
                && Convert.ToInt64(ownSid, System.Globalization.CultureInfo.InvariantCulture) == targetSessionId)
            {
                throw new InvalidOperationException($"The session monitor cannot {action} its own Oracle session.");
            }
        }

        using var cmd = db.CreateCommandFromConnection(con);
        cmd.CommandText = sql;
        cmd.CommandTimeout = 30;
        cmd.ExecuteNonQuery();
    }

    private static void ForceDb2Application(IDatabaseService db, long applicationHandle)
    {
        using var con = db.GetConnection(null);
        con.Open();

        using (var current = db.CreateCommandFromConnection(con))
        {
            current.CommandText = BuildDb2CurrentApplicationHandleSql();
            current.CommandTimeout = 30;
            object? result = current.ExecuteScalar();
            if (result is not null and not DBNull
                && Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture) == applicationHandle)
            {
                throw new InvalidOperationException("The session monitor cannot terminate its own Db2 connection.");
            }
        }

        using var cmd = db.CreateCommandFromConnection(con);
        cmd.CommandText = BuildDb2ForceApplicationSql(applicationHandle);
        cmd.CommandTimeout = 60;
        using var reader = cmd.ExecuteReader();
        do
        {
            while (reader.Read())
            {
            }
        }
        while (reader.NextResult());
    }

    public async Task<NetezzaSkewResult> GetTableSkewAsync(
        string connectionName,
        string database,
        string schema,
        string table,
        CancellationToken cancellationToken = default)
    {
        var qualified = string.IsNullOrWhiteSpace(database)
            ? $"{schema}.{table}"
            : $"{database}.{schema}.{table}";

        return await Task.Run(() =>
        {
            var slices = new List<NetezzaSkewSlice>();
            var db = _databaseServiceResolver.GetDatabaseService(_generalApplicationData, connectionName);
            if (db is null)
            {
                return new NetezzaSkewResult
                {
                    QualifiedTable = qualified,
                    Summary = "No database connection."
                };
            }

            using var con = db.GetConnection(database);
            con.Open();
            using var cmd = db.CreateCommandFromConnection(con);
            cmd.CommandText = BuildSkewSnapshotSql(qualified);
            cmd.CommandTimeout = 300;
            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                slices.Add(new NetezzaSkewSlice
                {
                    DataSliceId = Convert.ToInt64(rdr.GetValue(0), System.Globalization.CultureInfo.InvariantCulture),
                    RowCount = Convert.ToInt64(rdr.GetValue(1), System.Globalization.CultureInfo.InvariantCulture)
                });
            }

            if (slices.Count == 0)
            {
                return new NetezzaSkewResult
                {
                    QualifiedTable = qualified,
                    Slices = slices,
                    Summary = "No slice data returned."
                };
            }

            long min = slices.Min(s => s.RowCount);
            long max = slices.Max(s => s.RowCount);
            long total = slices.Sum(s => s.RowCount);
            double skew = max == 0 ? 0 : (double)(max - min) / max;

            return new NetezzaSkewResult
            {
                QualifiedTable = qualified,
                Slices = slices,
                MinRows = min,
                MaxRows = max,
                TotalRows = total,
                SkewRatio = skew,
                Summary = $"slices={slices.Count}, min={min}, max={max}, total={total}, skew={(skew * 100):0.##}%"
            };
        }, cancellationToken);
    }
}
