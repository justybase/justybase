using System.Data.Common;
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
    public async Task ExecuteAsync_ReconnectsOnceWhenFirstConnectionIsBroken()
    {
        using var good = CreateDb();
        using var empty = new SqliteConnection("Data Source=:memory:");
        empty.Open();
        var calls = 0;
        DbConnection Factory() => Interlocked.Increment(ref calls) == 1 ? empty : good;
        var backend = new RunnerStatementBackend(
            Factory,
            ownsConnection: false,
            reconnectFactory: () => Task.FromResult<DbConnection>(Factory()),
            isBrokenConnection: ex => ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase));

        var rows = new List<object?[]>();
        var runner = new SqlExecutionRunner(backend);
        await foreach (var ev in runner.RunStreamingAsync(new SqlExecutionRequest(["SELECT id FROM t ORDER BY id"])))
        {
            if (ev is SqlExecutionEvent.Batch batch)
                rows.AddRange(batch.Rows.Select(r => (object?[])r));
            if (ev is SqlExecutionEvent.Failed failed)
                throw failed.Error;
        }

        Assert.Equal(2, rows.Count);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ExecuteAsync_MultiResultStatementYieldsSetPerQueryBatch()
    {
        using var conn = CreateDb();
        var backend = new RunnerStatementBackend(() => conn, ownsConnection: false);
        var runner = new SqlExecutionRunner(backend);

        var batches = new List<SqlExecutionEvent.Batch>();
        await foreach (var ev in runner.RunStreamingAsync(new SqlExecutionRequest(
            ["SELECT id FROM t ORDER BY id; SELECT name FROM t ORDER BY name"])))
        {
            if (ev is SqlExecutionEvent.Batch batch)
                batches.Add(batch);
            if (ev is SqlExecutionEvent.Failed failed)
                throw failed.Error;
        }

        var queryBatches = batches.Where(b => b.ColumnNames is not null).ToList();
        Assert.Equal(2, queryBatches.Count);
        Assert.Equal(["id"], queryBatches[0].ColumnNames);
        Assert.Equal(["name"], queryBatches[1].ColumnNames);
        Assert.Equal(typeof(long), queryBatches[0].FieldTypes![0]);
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
