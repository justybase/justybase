using System.Data.Common;
using System.Globalization;
using JustyBase.PluginCommon.Models;

namespace JustyBase.IntegrationTests;

/// <summary>
/// Phase 4 live verification: EXPLAIN PLAN text + tuning hints, EXPLAIN
/// ANALYZE actuals (privileged variant), DBMS_STATS + ALTER TABLE MOVE
/// maintenance, cached-plan readback, and cross-session KILL SESSION
/// (privileged variant; unprivileged runs soft-pass on ORA-01031 after a
/// local cancel so the workload never lingers).
/// </summary>
[Trait("Category", "OracleLive")]
[Collection("OracleLive")]
public sealed class OraclePhase4LiveTests
{
    [Fact]
    public void ExplainPlanText_ReturnsPipePlanAndAdvisorHints()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)[^8..];
        string table = $"JB4E_{stamp}";
        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        try
        {
            Execute(connection, $"CREATE TABLE {table} (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(50))");
            Execute(connection, $"INSERT INTO {table} SELECT LEVEL, 'n' || LEVEL FROM DUAL CONNECT BY LEVEL <= 2000");

            string sql = $"SELECT * FROM {table} WHERE ID = 5";
            string plan = service.ExplainPlanText(sql);

            Assert.Contains("SELECT STATEMENT", plan, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("TABLE ACCESS", plan, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(table.ToUpperInvariant(), plan, StringComparison.OrdinalIgnoreCase);

            var hints = ((JustyBase.PluginCommon.Contracts.IExplainTuningAdvisor)service).GetTuningHints(plan, sql);
            Assert.Contains(hints, h => h.Contains("ORTA-001", StringComparison.Ordinal));
        }
        finally
        {
            TryExecute(connection, $"DROP TABLE {table} PURGE");
        }
    }

    [Fact]
    public void ExplainAnalyzeText_ProducesActuals()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        bool privilegedRequired = IsPrivilegedRequired();
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)[^8..];
        string table = $"JB4A_{stamp}";
        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        try
        {
            Execute(connection, $"CREATE TABLE {table} (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(50))");
            Execute(connection, $"INSERT INTO {table} SELECT LEVEL, 'n' || LEVEL FROM DUAL CONNECT BY LEVEL <= 1000");

            string plan;
            try
            {
                plan = service.ExplainAnalyzeText($"SELECT ID, NAME FROM {table} WHERE ID = 5");
            }
            catch (DbException ex) when (!privilegedRequired && IsInsufficientPrivilege(ex))
            {
                return;
            }

            Assert.Contains("A-Rows", plan, StringComparison.Ordinal);
            Assert.Contains(table.ToUpperInvariant(), plan, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryExecute(connection, $"DROP TABLE {table} PURGE");
        }
    }

    [Fact]
    public void Maintenance_GatherStatsAndMoveRebuildIndexes()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        string schema = settings.User.ToUpperInvariant();
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)[^8..];
        string table = $"JB4M_{stamp}";
        string index = $"JB4IX_{stamp}";
        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        try
        {
            Execute(connection, $"CREATE TABLE {table} (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(50))");
            Execute(connection, $"CREATE INDEX {index} ON {table} (NAME)");
            Execute(connection, $"INSERT INTO {table} SELECT LEVEL, 'n' || LEVEL FROM DUAL CONNECT BY LEVEL <= 100");

            Execute(connection, service.GetGenerateStats(settings.Database, schema, table));
            string? analyzed = ExecuteScalar(connection,
                $"SELECT TO_CHAR(LAST_ANALYZED, 'YYYY-MM-DD') FROM ALL_TABLES WHERE OWNER = '{schema}' AND TABLE_NAME = '{table}'") as string;
            Assert.False(string.IsNullOrWhiteSpace(analyzed), "DBMS_STATS did not record LAST_ANALYZED.");

            string groom = service.GetGroom(settings.Database, schema, table);
            foreach (string statement in SplitTwoStatements(groom))
            {
                Execute(connection, statement);
            }

            string? indexStatus = ExecuteScalar(connection,
                $"SELECT STATUS FROM ALL_INDEXES WHERE INDEX_NAME = '{index}'") as string;
            Assert.Equal("VALID", indexStatus);
        }
        finally
        {
            TryExecute(connection, $"DROP TABLE {table} PURGE");
        }
    }

    [Fact]
    public void CachedPlan_FindByMarkerAndReadback()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        bool privilegedRequired = IsPrivilegedRequired();
        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        ExecuteScalar(connection, "SELECT /*JBPHASE4CACHE*/ COUNT(*) FROM DUAL");

        string? sqlId;
        try
        {
            sqlId = service.FindSqlIdByText("JBPHASE4CACHE");
        }
        catch (DbException ex) when (ex.Message.Contains("ORA-00942", StringComparison.Ordinal))
        {
            // This server's test user lacks SELECT on V$SQL (no SELECT_CATALOG_ROLE):
            // an environment limitation, identical in-process — soft-skip unless privileged.
            Assert.False(privilegedRequired, "Privileged run must read V$SQL (SELECT_CATALOG_ROLE).");
            return;
        }
        if (sqlId is null)
        {
            Assert.False(privilegedRequired, "Privileged run must find the marker statement in V$SQL.");
            return;
        }

        string plan = service.GetCachedPlanText(sqlId);
        Assert.Contains("SELECT STATEMENT", plan, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task KillSessionSql_TerminatesCpuBoundWorkload()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        bool privilegedRequired = IsPrivilegedRequired();
        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        var sessionReady = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        DbCommand? workloadCommand = null;
        var workload = Task.Run(() =>
        {
            using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
            connection.Open();
            int sid = Convert.ToInt32(
                ExecuteScalar(connection, "SELECT SYS_CONTEXT('USERENV', 'SID') FROM DUAL"),
                CultureInfo.InvariantCulture);
            sessionReady.TrySetResult(sid);

            using DbCommand cmd = connection.CreateCommand();
            workloadCommand = cmd;
            cmd.CommandTimeout = 180;
            cmd.CommandText = "DECLARE v NUMBER := 0; BEGIN FOR i IN 1..500000000 LOOP v := v + SQRT(i); END LOOP; END;";
            return cmd.ExecuteScalar();
        });

        int sessionId = await sessionReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Task.Delay(2000);
        Assert.False(
            workload.IsCompleted,
            $"Workload finished before kill (status={workload.Status}, error={workload.Exception?.GetBaseException().Message}).");

        try
        {
            int serial = service.GetSessionSerial(sessionId);
            service.KillSessionSql(sessionId, serial);
        }
        catch (Exception ex) when (!privilegedRequired && IsInsufficientPrivilege(ex))
        {
            workloadCommand?.Cancel();
            await SuppressAsync(workload);
            return;
        }

        bool completed = await Task.WhenAny(workload, Task.Delay(30_000)) == workload;
        Assert.True(completed, "Workload did not stop within 30s after ALTER SYSTEM KILL SESSION.");
        Assert.True(workload.IsFaulted, "Killed workload must fault, not complete successfully.");

        using DbConnection verify = service.GetConnection(settings.Database, pooling: false);
        verify.Open();
        Assert.Equal(1, Convert.ToInt32(ExecuteScalar(verify, "SELECT 1 FROM DUAL"), CultureInfo.InvariantCulture));
    }

    private static bool IsPrivilegedRequired()
        => string.Equals(
            Environment.GetEnvironmentVariable("JUSTYBASE_ORACLE_PRIVILEGED"),
            "1",
            StringComparison.Ordinal);

    private static bool IsInsufficientPrivilege(Exception ex)
        => ex.Message.Contains("ORA-01031", StringComparison.Ordinal)
        || ex.Message.Contains("ORA-00942", StringComparison.Ordinal);

    private static async Task SuppressAsync(Task workload)
    {
        try
        {
            await workload;
        }
        catch (Exception)
        {
            // Expected: local cancel aborts the workload.
        }
    }

    private static IEnumerable<string> SplitTwoStatements(string script)
    {
        // The groom script shape is fixed: [comments] ALTER ... MOVE; BEGIN ... END;
        int alterEnd = script.IndexOf("MOVE;", StringComparison.Ordinal);
        Assert.True(alterEnd > 0, $"Unexpected groom script shape: {script}");
        // ODP.NET on 19c rejects a trailing statement terminator on
        // ALTER TABLE ... MOVE with ORA-14133; the editor runner strips
        // terminators, so the live test must do the same.
        yield return script[..(alterEnd + 5)].TrimEnd(';');
        yield return script[(alterEnd + 5)..];
    }

    private static void Execute(DbConnection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void TryExecute(DbConnection connection, string sql)
    {
        try
        {
            Execute(connection, sql);
        }
        catch (DbException)
        {
            // Cleanup is best-effort; unique names make leftovers harmless.
        }
    }

    private static object? ExecuteScalar(DbConnection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
