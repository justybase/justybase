using System.Data.Common;
using System.Diagnostics;
using JustyBase.NetezzaDriver;

namespace JustyBase.IntegrationTests;

/// <summary>
/// Regression guard for the abort path on a plain SELECT (no external table):
/// cancelling a running query must leave the Netezza session usable and must
/// not destroy session objects (temporary tables). This is the exact shape of
/// the editor Abort button (<see cref="DbCommand.Cancel"/> → driver cancel).
/// </summary>
[Trait("Category", "Integration")]
public sealed class NetezzaCancelSessionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output = output;

    // Same heavy cross-join as the editor acceptance scenario.
    private const string HeavySql =
        """
        SELECT F1.PRODUCTKEY, COUNT(DISTINCT (F1.PRODUCTKEY / F2.PRODUCTKEY))
        FROM
        ( SELECT * FROM JUST_DATA..FACTPRODUCTINVENTORY LIMIT 30000) F1,
        ( SELECT * FROM JUST_DATA..FACTPRODUCTINVENTORY LIMIT 30000) F2
        GROUP BY 1
        LIMIT 500
        """;

    [Fact]
    public async Task CancelPlainSelect_KeepsSessionAndTemporaryTableUsable()
    {
        using NzConnection connection = NetezzaLiveTestHost.OpenConnection();
        connection.CommandTimeout = TimeSpan.FromSeconds(120);

        const string tempTable = "TT_CANCEL_GUARD";
        using (DbCommand setup = connection.CreateCommand())
        {
            setup.CommandText = $"DROP TABLE {tempTable} IF EXISTS";
            setup.ExecuteNonQuery();
            setup.CommandText = $"CREATE TEMP TABLE {tempTable} AS (SELECT 1 AS COLUMN_ONE) DISTRIBUTE ON RANDOM";
            setup.ExecuteNonQuery();
        }

        DbCommand? heavy = null;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> run = Task.Run(() =>
        {
            using DbCommand command = connection.CreateCommand();
            command.CommandText = HeavySql;
            heavy = command;
            started.SetResult();
            return command.ExecuteNonQuery();
        });

        await started.Task;

        // Cancel only while the backend really reports this query as active
        // (avoids a flaky "finished before cancel" race on a fast server).
        bool cancelledWhileActive = await CancelWhileActiveAsync(connection, run);
        _output.WriteLine($"cancelledWhileActive={cancelledWhileActive} runCompleted={run.IsCompleted} pid={connection.Pid}");
        if (!cancelledWhileActive)
        {
            await run;
            return; // Query finished before the cancel window; nothing to assert.
        }

        var stopwatch = Stopwatch.StartNew();
        var completed = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.Same(run, completed);
        var error = await Record.ExceptionAsync(() => run);
        Assert.NotNull(error);
        Assert.True(
            error.Message.Contains("cancel", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("rolled back", StringComparison.OrdinalIgnoreCase),
            $"Expected a cancellation failure, got: {error.GetType().Name}: {error.Message}");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15), $"cancel took {stopwatch.Elapsed}");

        // Same session, same connection: the temp table from before the cancel
        // must still exist and a new statement must run.
        using DbCommand verify = connection.CreateCommand();
        verify.CommandText = $"SELECT COLUMN_ONE FROM {tempTable}";
        using DbDataReader reader = verify.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));
        reader.Close();

        verify.CommandText = "SELECT 1";
        Assert.Equal(1, Convert.ToInt32(verify.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));

        try
        {
            verify.CommandText = $"DROP TABLE {tempTable}";
            verify.ExecuteNonQuery();
        }
        catch (Exception)
        {
            // temp table disappears with the session; best effort only
        }

        GC.KeepAlive(heavy);
    }

    private async Task<bool> CancelWhileActiveAsync(NzConnection connection, Task running)
    {
        using NzConnection inspector = NetezzaLiveTestHost.OpenConnection();
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(10) && !running.IsCompleted)
        {
            using (DbCommand query = inspector.CreateCommand())
            {
                query.CommandText =
                    $"SELECT COUNT(1) FROM _V_SESSION WHERE STATUS = 'active' AND PID = {connection.Pid}";
                long active = Convert.ToInt64(query.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
                _output.WriteLine($"poll active={active} elapsed={deadline.ElapsedMilliseconds}ms completed={running.IsCompleted}");
                if (active > 0)
                {
                    connection.CancelQuery();
                    return true;
                }
            }

            await Task.Delay(250);
        }

        return false;
    }
}
