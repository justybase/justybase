using System.Data.Common;
using System.Globalization;
using JustyBase.PluginCommon.Models;

namespace JustyBase.IntegrationTests;

/// <summary>
/// Phase 2 live verification: connection-string composition (separate port,
/// override, per-connection TNS admin alias), session initialization
/// (current schema + NLS), DBMS_OUTPUT capture, PL/SQL compile diagnostics
/// and cross-session SQL cancel. The cancel fact needs the privileged
/// container variant (JUSTYBASE_ORACLE_PRIVILEGED=1); without it, a
/// privilege error is a soft pass because the throwaway user cannot
/// ALTER SYSTEM. Category <c>OracleLive</c> keeps this out of default gates.
/// </summary>
[Trait("Category", "OracleLive")]
[Collection("OracleLive")]
public sealed class OraclePhase2LiveTests
{
    [Fact]
    public void ConnectionModes_PortSeparateOverrideAndTnsAlias()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        // Port as its own field (the saved-connection form shape).
        AssertSelectOne(CreateService(settings, oracleOptions: null, ip: settings.Host, port: settings.Port.ToString(CultureInfo.InvariantCulture), database: settings.Database));

        // Full connect-string override.
        AssertSelectOne(CreateService(settings, new OracleConnectionOptions
        {
            ConnectStringOverride = $"{settings.Host}:{settings.Port}/{settings.Database}",
        }, ip: string.Empty, port: string.Empty, database: settings.Database));

        // TNS alias resolved from a per-connection TNS_ADMIN directory.
        string tnsDir = Path.Combine(Path.GetTempPath(), $"jb-tns-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tnsDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tnsDir, "tnsnames.ora"),
                $"JBPHASE2=(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST={settings.Host})(PORT={settings.Port}))(CONNECT_DATA=(SERVICE_NAME={settings.Database})))" + Environment.NewLine);
            AssertSelectOne(CreateService(settings, new OracleConnectionOptions
            {
                TnsAdminDirectory = tnsDir,
            }, ip: string.Empty, port: string.Empty, database: "JBPHASE2"));
        }
        finally
        {
            Directory.Delete(tnsDir, recursive: true);
        }
    }

    [Fact]
    public void SessionInit_CurrentSchemaAndNlsDateFormat()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        OraclePlugin.Oracle service = CreateService(settings, new OracleConnectionOptions
        {
            CurrentSchema = settings.User,
            NlsDateFormat = "YYYY-MM-DD",
        }, ip: settings.Host, port: settings.Port.ToString(CultureInfo.InvariantCulture), database: settings.Database);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        service.ConfigureOpenConnection(connection);

        string? currentSchema = ExecuteScalar(connection, "SELECT SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') FROM DUAL") as string;
        Assert.Contains(settings.User.ToUpperInvariant(), currentSchema, StringComparison.OrdinalIgnoreCase);

        string? formatted = ExecuteScalar(connection, "SELECT TO_CHAR(SYSDATE) FROM DUAL") as string;
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", formatted ?? string.Empty);
    }

    [Fact]
    public void DbmsOutput_DrainedAfterPlSqlBlock()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        service.ConfigureOpenConnection(connection);

        var captured = new List<string>();
        service.DbMessageAction = captured.Add;

        const string block = "BEGIN DBMS_OUTPUT.PUT_LINE('hello-p2'); DBMS_OUTPUT.PUT_LINE('second-line'); END;";
        Execute(connection, block);
        service.OnStatementExecuted(connection, block);
        Assert.Equal(["hello-p2", "second-line"], captured);

        // Disabled capture: nothing is drained into the log, but the buffer
        // still holds the line for an explicit drain.
        service.SetStatementOutputEnabled(false);
        const string offBlock = "BEGIN DBMS_OUTPUT.PUT_LINE('while-off'); END;";
        Execute(connection, offBlock);
        service.OnStatementExecuted(connection, offBlock);
        Assert.Equal(2, captured.Count);
        Assert.Equal(["while-off"], service.DrainDbmsOutput(connection));
    }

    [Fact]
    public void CompileErrors_InvalidProcedureReported()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)[^8..];
        string proc = $"JB2BAD_{stamp}";
        string missingTable = $"NOPE_{stamp}";
        string sql = $"CREATE OR REPLACE PROCEDURE {proc} AS BEGIN SELECT * FROM {missingTable}; END;";

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        try
        {
            Execute(connection, sql);

            IReadOnlyList<CompileErrorInfo> errors = service.GetCompileErrorsForStatement(sql);
            Assert.NotEmpty(errors);
            Assert.Contains(errors, e => e.Text.Contains("ORA-00942", StringComparison.Ordinal) || e.Text.Contains("PLS-", StringComparison.Ordinal));

            var (position, length) = service.HandleExceptions(
                sql.AsSpan(),
                new Exception("ORA-06550: line 1, column 25:\nPLS-00201: identifier 'X' must be declared"));
            Assert.True(position >= 0 && position < sql.Length, $"Unexpected error position {position}");
            Assert.True(length >= 1);
        }
        finally
        {
            TryExecute(connection, $"DROP PROCEDURE {proc}");
        }
    }

    [Fact]
    public async Task CancelSessionSql_CancelsCpuBoundWorkload()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        bool privilegedRequired = string.Equals(
            Environment.GetEnvironmentVariable("JUSTYBASE_ORACLE_PRIVILEGED"),
            "1",
            StringComparison.Ordinal);

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        var sessionReady = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        DbCommand? workloadCommand = null;
        var workload = Task.Run(() =>
        {
            // The worker owns its connection end-to-end (ODP.NET connections
            // are not meant to hop threads mid-flight).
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
            $"CPU-bound workload finished before cancellation (status={workload.Status}, error={workload.Exception?.GetBaseException().Message}).");

        try
        {
            int serial = service.GetSessionSerial(sessionId);
            service.CancelSessionSql(sessionId, serial);
        }
        catch (Exception ex) when (!privilegedRequired && IsInsufficientPrivilege(ex))
        {
            // Unprivileged throwaway user: fall back to local command cancel
            // so the workload does not linger, and pass softly.
            workloadCommand?.Cancel();
            await SuppressAsync(workload);
            return;
        }

        bool completed = await Task.WhenAny(workload, Task.Delay(30_000)) == workload;
        Assert.True(completed, "Workload did not stop within 30s after ALTER SYSTEM CANCEL SQL.");

        Exception? error = workload.Exception?.Flatten().InnerException;
        Assert.True(
            error?.Message.Contains("ORA-01013", StringComparison.Ordinal) == true,
            $"Expected ORA-01013 cancellation, got: {error}");

        // Cancel keeps the victim session usable (unlike KILL SESSION); a
        // fresh connection proves the instance/session state is healthy.
        using DbConnection verify = service.GetConnection(settings.Database, pooling: false);
        verify.Open();
        Assert.Equal(1, Convert.ToInt32(ExecuteScalar(verify, "SELECT 1 FROM DUAL"), CultureInfo.InvariantCulture));
    }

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

    private static OraclePlugin.Oracle CreateService(
        OracleLiveTestHost.OracleLiveSettings settings,
        OracleConnectionOptions? oracleOptions,
        string ip,
        string port,
        string database)
        => new(new DbConnectionOptions(
            Username: settings.User,
            Password: settings.Password,
            Port: port,
            Ip: ip,
            Database: database)
        {
            OracleOptions = oracleOptions,
        });

    private static void AssertSelectOne(OraclePlugin.Oracle service)
    {
        using DbConnection connection = service.GetConnection(null, pooling: false);
        connection.Open();
        Assert.Equal(1, Convert.ToInt32(ExecuteScalar(connection, "SELECT 1 FROM DUAL"), CultureInfo.InvariantCulture));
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
