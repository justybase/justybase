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
/// connections that must survive across statements (editor orchestration), reading
/// the current connection from a mutable holder so connection switches take effect.
/// When <paramref name="reconnectFactory"/> and <paramref name="isBrokenConnection"/>
/// are provided, a failure before the first chunk is yielded triggers one reconnect
/// and a single statement retry; failures mid-stream surface as-is (rows already
/// yielded cannot be replayed).
/// </summary>
public sealed class RunnerStatementBackend(
    Func<DbConnection> connectionFactory,
    Func<DbConnection, DbCommand>? commandFactory = null,
    Action<DbCommand>? configureCommand = null,
    int chunkSize = 500,
    bool ownsConnection = true,
    Func<Task<DbConnection>>? reconnectFactory = null,
    Func<Exception, bool>? isBrokenConnection = null) : ISqlExecutionBackend
{
    public async IAsyncEnumerable<SqlExecutionEvent> ExecuteAsync(
        int statementIndex,
        string sql,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        int size = chunkSize > 0 ? chunkSize : 500;

        var connection = connectionFactory();
        var commands = new List<DbCommand>();
        DbDataReader? reader = null;
        try
        {
            List<string>? names = null;
            List<string>? types = null;
            var chunk = new List<IReadOnlyList<object?>>();
            var exhausted = false;
            var zeroFieldAffected = 0;
            var reconnectsUsed = 0;

            // Phase A (retryable, nothing yielded yet): open the reader and prime
            // the first chunk. A broken-connection failure here reconnects once
            // and retries the statement from scratch.
            while (reader is null)
            {
                try
                {
                    var command = commandFactory?.Invoke(connection) ?? connection.CreateCommand();
                    commands.Add(command);
                    configureCommand?.Invoke(command);
                    command.CommandText = sql;
                    reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

                    if (reader.FieldCount == 0)
                    {
                        zeroFieldAffected = Math.Max(reader.RecordsAffected, 0);
                        break;
                    }

                    names = new List<string>(reader.FieldCount);
                    types = new List<string>(reader.FieldCount);
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        names.Add(reader.GetName(i));
                        types.Add(reader.GetDataTypeName(i));
                    }

                    int ordinalCount = reader.FieldCount;
                    while (chunk.Count < size)
                    {
                        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            exhausted = true;
                            break;
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        chunk.Add(ReadRow(reader, ordinalCount));
                    }
                }
                catch (Exception ex) when (reconnectsUsed == 0
                    && reconnectFactory is not null
                    && isBrokenConnection is not null
                    && ex is not OperationCanceledException
                    && isBrokenConnection(ex))
                {
                    reconnectsUsed++;
                    reader?.Dispose();
                    reader = null;
                    names = null;
                    types = null;
                    chunk.Clear();
                    if (ownsConnection)
                        connection.Dispose();
                    connection = await reconnectFactory().ConfigureAwait(false);
                }
            }

            if (names is null)
            {
                yield return new SqlExecutionEvent.Batch(statementIndex, sql, [], zeroFieldAffected);
                yield break;
            }

            // Phase B: stream the primed chunk, then the remaining rows.
            if (chunk.Count > 0 || names is not null)
            {
                yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types);
                names = null;
                types = null;
                chunk = new List<IReadOnlyList<object?>>();
            }

            int ordinals = reader!.FieldCount;
            while (!exhausted && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                chunk.Add(ReadRow(reader, ordinals));
                if (chunk.Count >= size)
                {
                    yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types);
                    chunk = new List<IReadOnlyList<object?>>();
                }
            }

            if (chunk.Count > 0)
            {
                yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types);
            }
        }
        finally
        {
            reader?.Dispose();
            foreach (var command in commands)
                command.Dispose();
            if (ownsConnection)
                connection.Dispose();
        }
    }

    private static object?[] ReadRow(DbDataReader reader, int ordinalCount)
    {
        var row = new object?[ordinalCount];
        for (var i = 0; i < ordinalCount; i++)
        {
            row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }
        return row;
    }
}
