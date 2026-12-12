using JustyBase.Core.Execution;
using JustyBase.Services.Documents;
using Microsoft.Data.Sqlite;

namespace JustyBase.Tests;

/// <summary>Shared-runner backend/executor pilot used by ColumnProfileService.</summary>
public sealed class RunnerStatementBackendTests
{
    [Fact]
    public async Task ExecuteAsync_QueryReturnsColumnsAndRows()
    {
        using var conn = CreateDb();

        var result = await RunnerStatementExecutor.ExecuteAsync(
            () => conn, "SELECT id, name FROM t ORDER BY id");

        Assert.Equal(["id", "name"], result.Columns);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(1L, Convert.ToInt64(result.Rows[0][0]));
        Assert.Equal("bob", result.Rows[1][1]);
    }

    [Fact]
    public async Task ExecuteAsync_NonQueryReportsRecordsAffected()
    {
        using var conn = CreateDb();

        var result = await RunnerStatementExecutor.ExecuteAsync(
            () => conn, "INSERT INTO t VALUES (3, 'cy')");

        Assert.Empty(result.Rows);
        Assert.Equal(1, result.RecordsAffected);
    }

    [Fact]
    public async Task ExecuteAsync_SharedConnectionSurvivesWhenNotOwned()
    {
        using var conn = CreateDb();
        var backend = new RunnerStatementBackend(() => conn, ownsConnection: false);
        var runner = new SqlExecutionRunner(backend);

        var rows = new List<SqlExecutionEvent>();
        await foreach (var ev in runner.RunStreamingAsync(new SqlExecutionRequest(
            ["SELECT id FROM t ORDER BY id", "SELECT COUNT(*) FROM t"])))
        {
            rows.Add(ev);
        }

        Assert.Equal(System.Data.ConnectionState.Open, conn.State);
        Assert.Equal(2, rows.OfType<SqlExecutionEvent.Completed>().Count());
        Assert.Contains(rows, e => e is SqlExecutionEvent.Batch b && b.Rows.Count == 2);
    }

    [Fact]
    public async Task ExecuteAsync_FailureRethrowsDriverException()
    {
        using var conn = CreateDb();

        await Assert.ThrowsAsync<SqliteException>(() =>
            RunnerStatementExecutor.ExecuteAsync(() => conn, "SELECT * FROM missing_table"));
    }

    private static SqliteConnection CreateDb()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "CREATE TABLE t (id INTEGER, name TEXT); INSERT INTO t VALUES (1, 'ala'), (2, 'bob');";
        cmd.ExecuteNonQuery();
        return conn;
    }
}
