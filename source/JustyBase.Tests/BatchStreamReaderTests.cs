using JustyBase.Core.Execution;
using JustyBase.Services.Documents;

namespace JustyBase.Tests;

/// <summary>
/// <see cref="BatchStreamReader"/> adapts streamed runner batches to the
/// synchronous <see cref="System.Data.Common.DbDataReader"/> shape the Avalonia
/// result loading (preview/spill) consumes.
/// </summary>
public sealed class BatchStreamReaderTests
{
    [Fact]
    public async Task ReadAllRowsAcrossChunksAndReportsSchema()
    {
        var backend = new SequenceBackend(
        [
            (i, sql) => QueryBatch(i, sql, [[1, "ala"], [2, null]], ["id", "name"], [typeof(int), typeof(string)]),
            (_, _) => ContinuationBatch([[3, "cyryl"]]),
        ]);

        var (enumerator, reader) = await CreateReaderAsync(backend);
        await using var _ = enumerator;

        Assert.Equal(2, reader.FieldCount);
        Assert.True(reader.HasRows);
        Assert.Equal("id", reader.GetName(0));
        Assert.Equal("INT", reader.GetDataTypeName(0));
        Assert.Equal(typeof(int), reader.GetFieldType(0));
        Assert.Equal(typeof(string), reader.GetFieldType(1));
        Assert.Equal(-1, reader.RecordsAffected);

        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetValue(0));
        Assert.Equal("ala", reader.GetString(1));
        Assert.False(reader.IsDBNull(1));

        Assert.True(reader.Read());
        Assert.True(reader.IsDBNull(1));
        Assert.Equal(DBNull.Value, reader.GetValue(1));

        Assert.True(reader.Read());
        Assert.Equal(3, reader.GetValue(0));

        Assert.False(reader.Read());
        Assert.False(reader.NextResult());
        Assert.IsType<SqlExecutionEvent.Completed>(reader.EndEvent);
    }

    [Fact]
    public async Task NextResultCrossesZeroFieldAndSecondQuerySets()
    {
        var backend = new SequenceBackend(
        [
            (i, sql) => QueryBatch(i, sql, [[1]], ["id"], [typeof(int)]),
            (i, sql) => new SqlExecutionEvent.Batch(i, sql, [], RecordsAffected: 3),
            (i, sql) => QueryBatch(i, sql, [["x"], ["y"]], ["name"], [typeof(string)]),
        ]);

        var (enumerator, reader) = await CreateReaderAsync(backend);
        await using var _ = enumerator;

        Assert.True(reader.Read());
        Assert.False(reader.Read());

        Assert.True(reader.NextResult());
        Assert.Equal(0, reader.FieldCount);
        Assert.False(reader.HasRows);
        Assert.Equal(3, reader.RecordsAffected);
        Assert.False(reader.Read());

        Assert.True(reader.NextResult());
        Assert.Equal("name", reader.GetName(0));
        Assert.Equal(-1, reader.RecordsAffected);
        Assert.True(reader.Read());
        Assert.Equal("x", reader.GetValue(0));
        Assert.True(reader.Read());
        Assert.Equal("y", reader.GetValue(0));
        Assert.False(reader.Read());
        Assert.False(reader.NextResult());
    }

    [Fact]
    public async Task EmptyQuerySetHasSchemaNoRows()
    {
        var backend = new SequenceBackend(
        [
            (i, sql) => QueryBatch(i, sql, [], ["id", "name"], [typeof(int), typeof(string)]),
        ]);

        var (enumerator, reader) = await CreateReaderAsync(backend);
        await using var _ = enumerator;

        Assert.Equal(2, reader.FieldCount);
        Assert.False(reader.HasRows);
        Assert.False(reader.Read());
        Assert.False(reader.NextResult());
    }

    [Fact]
    public async Task BackendFailureMidStreamThrowsFromRead()
    {
        var backend = new SequenceBackend(
        [
            (i, sql) => QueryBatch(i, sql, [[1]], ["id"], [typeof(int)]),
            (_, _) => throw new InvalidOperationException("stream broke"),
        ]);

        var (enumerator, reader) = await CreateReaderAsync(backend);
        await using var _ = enumerator;

        Assert.True(reader.Read());
        var ex = Assert.Throws<InvalidOperationException>(() => reader.Read());
        Assert.Contains("stream broke", ex.Message);
    }

    [Fact]
    public async Task CloseAndDispose_DoNotRecurse()
    {
        // Regression: Dispose(bool) must not route through the virtual Close()
        // (and vice versa) — that pairing overflowed the stack on first dispose.
        var backend = new SequenceBackend(
        [
            (i, sql) => QueryBatch(i, sql, [[1]], ["id"], [typeof(int)]),
        ]);

        var (enumerator, reader) = await CreateReaderAsync(backend);
        await using var _ = enumerator;

        reader.Close();
        Assert.True(reader.IsClosed);
        reader.Dispose();
        Assert.True(reader.IsClosed);
    }

    private static async Task<(IAsyncEnumerator<SqlExecutionEvent> Enumerator, BatchStreamReader Reader)> CreateReaderAsync(
        ISqlExecutionBackend backend)
    {
        var runner = new SqlExecutionRunner(backend);
        var enumerator = runner.RunStreamingAsync(new SqlExecutionRequest(["SELECT x"])).GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync()); // Started
        Assert.True(await enumerator.MoveNextAsync()); // first Batch
        var first = Assert.IsType<SqlExecutionEvent.Batch>(enumerator.Current);
        return (enumerator, new BatchStreamReader(enumerator, first));
    }

    private static SqlExecutionEvent.Batch QueryBatch(
        int index, string sql, object?[][] rows, string[] names, Type[] fieldTypes) =>
        new(index, sql, rows, -1, names, names.Select(_ => "INT").ToArray(), fieldTypes);

    private static SqlExecutionEvent.Batch ContinuationBatch(object?[][] rows) =>
        new(0, "SELECT x", rows);

    private sealed class SequenceBackend(
        IReadOnlyList<Func<int, string, SqlExecutionEvent>> events) : ISqlExecutionBackend
    {
        public async IAsyncEnumerable<SqlExecutionEvent> ExecuteAsync(
            int statementIndex,
            string sql,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var make in events)
                yield return make(statementIndex, sql);
            await Task.CompletedTask;
        }
    }
}
