using System.Data.Common;
using JustyBase.Core.Execution;
using JustyBase.Services.Documents;
using Microsoft.Data.Sqlite;

namespace JustyBase.Tests;

/// <summary>
/// Microsoft.Data.Sqlite's <see cref="DbCommand.Cancel"/> is a no-op, so Abort
/// for SQLite goes through <see cref="SqliteInterrupt"/> (native
/// <c>sqlite3_interrupt</c>). These tests pin that behavior on the exact shape
/// that used to ignore Abort: a single-step aggregate over a recursive CTE.
/// </summary>
public sealed class SqliteInterruptTests
{
    private const string LongAggregateSql =
        "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 30000000) SELECT count(*) FROM c";

    [Fact]
    public async Task TryInterrupt_StopsRunningAggregateThroughRunnerBackend()
    {
        string root = Path.Combine(Path.GetTempPath(), $"justybase-sqlite-interrupt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var connection = new SqliteConnection($"Data Source={Path.Combine(root, "t.db")}");
            connection.Open();
            await using var _connection = connection;

            DbCommand? captured = null;
            var backend = new RunnerStatementBackend(
                () => connection,
                configureCommand: cmd => captured = cmd,
                ownsConnection: false,
                commandBehavior: System.Data.CommandBehavior.SequentialAccess);
            var runner = new SqlExecutionRunner(backend);

            var run = Task.Run(async () =>
            {
                await foreach (var ev in runner.RunStreamingAsync(new SqlExecutionRequest([LongAggregateSql])))
                {
                    if (ev is SqlExecutionEvent.Failed failed)
                        throw failed.Error;
                }
            });

            // Wait until the backend command exists and is executing, then interrupt.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (Volatile.Read(ref captured) is null && DateTime.UtcNow < deadline)
                await Task.Delay(25);
            Assert.NotNull(captured);
            await Task.Delay(300);

            Assert.True(SqliteInterrupt.TryInterrupt(captured!.Connection));

            var ex = await Assert.ThrowsAnyAsync<SqliteException>(async () => await run.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Contains("interrupt", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void TryInterrupt_NullOrClosedConnection_ReturnsFalse()
    {
        Assert.False(SqliteInterrupt.TryInterrupt(null));

        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        connection.Close();
        Assert.False(SqliteInterrupt.TryInterrupt(connection));
    }
}
