using System.Data.Common;
using JustyBase.Core.Execution;

namespace JustyBase.Services.Documents;

/// <summary>Materialized result of one statement executed through the shared runner.</summary>
public sealed record RunnerQueryResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> ColumnTypes,
    IReadOnlyList<object?[]> Rows,
    long RecordsAffected);

/// <summary>
/// Executes statements through the shared <see cref="SqlExecutionRunner"/> streaming
/// pipeline (the same lifecycle the desktop host uses). Pilot adoption surface for
/// self-contained query paths; the interactive editor orchestration in
/// <see cref="SqlExecutionService"/> keeps its own stack for now.
/// </summary>
public static class RunnerStatementExecutor
{
    public static async Task<RunnerQueryResult> ExecuteAsync(
        Func<DbConnection> connectionFactory,
        string sql,
        Func<DbConnection, DbCommand>? commandFactory = null,
        Action<DbCommand>? configureCommand = null,
        int chunkSize = 500,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);

        var backend = new RunnerStatementBackend(connectionFactory, commandFactory, configureCommand, chunkSize);
        var runner = new SqlExecutionRunner(backend);
        IReadOnlyList<string> columns = Array.Empty<string>();
        IReadOnlyList<string> columnTypes = Array.Empty<string>();
        var rows = new List<object?[]>();
        long recordsAffected = 0;

        await foreach (var ev in runner.RunStreamingAsync(
            new SqlExecutionRequest([sql]), cancellationToken).ConfigureAwait(false))
        {
            switch (ev)
            {
                case SqlExecutionEvent.Batch batch:
                    if (batch.ColumnNames is not null)
                    {
                        columns = batch.ColumnNames;
                        columnTypes = batch.ColumnTypes ?? [];
                    }
                    if (batch.RecordsAffected >= 0 && batch.Rows.Count == 0 && batch.ColumnNames is null)
                        recordsAffected = batch.RecordsAffected;
                    foreach (var row in batch.Rows)
                        rows.Add((object?[])row);
                    break;
                case SqlExecutionEvent.Failed failed:
                    throw failed.Error;
            }
        }

        return new RunnerQueryResult(columns, columnTypes, rows, recordsAffected);
    }
}

/// <summary>
/// <see cref="ISqlExecutionBackend"/> over an ADO.NET connection factory: runs one
/// statement per call and yields fixed-size row chunks (first chunk carries column
/// metadata). By default the backend owns (and disposes) the factory-provided
/// connection per statement; pass <c>ownsConnection: false</c> for session-owned
/// connections that must survive across statements (editor orchestration).
/// </summary>
public sealed class RunnerStatementBackend(
    Func<DbConnection> connectionFactory,
    Func<DbConnection, DbCommand>? commandFactory = null,
    Action<DbCommand>? configureCommand = null,
    int chunkSize = 500,
    bool ownsConnection = true) : ISqlExecutionBackend
{
    public async IAsyncEnumerable<SqlExecutionEvent> ExecuteAsync(
        int statementIndex,
        string sql,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        int size = chunkSize > 0 ? chunkSize : 500;

        var connection = connectionFactory();
        try
        {
        await using var command = commandFactory?.Invoke(connection) ?? connection.CreateCommand();
        configureCommand?.Invoke(command);
        command.CommandText = sql;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (reader.FieldCount == 0)
        {
            yield return new SqlExecutionEvent.Batch(statementIndex, sql, [], Math.Max(reader.RecordsAffected, 0));
            yield break;
        }

        List<string>? names = new(reader.FieldCount);
        List<string>? types = new(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            names.Add(reader.GetName(i));
            types.Add(reader.GetDataTypeName(i));
        }

        var ordinalCount = reader.FieldCount;
        var chunk = new List<IReadOnlyList<object?>>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = new object?[ordinalCount];
            for (var i = 0; i < ordinalCount; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }
            chunk.Add(row);
            if (chunk.Count >= size)
            {
                yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types);
                names = null;
                types = null;
                chunk = new List<IReadOnlyList<object?>>();
            }
        }

        if (chunk.Count > 0 || names is not null)
        {
            yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types);
        }
        }
        finally
        {
            if (ownsConnection)
                connection.Dispose();
        }
    }
}
