using System.Data;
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
/// pipeline (the same lifecycle the desktop host uses). Self-contained query paths
/// (e.g. column profiling) use <see cref="ExecuteAsync"/>; the interactive editor
/// orchestration in <see cref="SqlExecutionService"/> drives the runner directly
/// with a session backend and statement interceptors.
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
/// Adapter from a delegate to <see cref="ISqlStatementInterceptor"/> so hosts can
/// implement per-statement hooks (safety gates, special commands, transforms) as
/// local functions capturing session state.
/// </summary>
public sealed class DelegateStatementInterceptor(
    Func<SqlStatementContext, CancellationToken, Task<SqlStatementDecision>> handler) : ISqlStatementInterceptor
{
    public async ValueTask<SqlStatementDecision> InterceptAsync(
        SqlStatementContext context, CancellationToken cancellationToken = default) =>
        await handler(context, cancellationToken).ConfigureAwait(false);
}

/// <summary>
/// <see cref="ISqlExecutionBackend"/> over an ADO.NET connection factory: runs one
/// statement per call and yields fixed-size row chunks (first chunk of each result
/// set carries column metadata: names, type names, CLR field types and numeric
/// scales when the driver reports them). Multi-result statements surface one
/// column-carrying batch per set. By default the backend owns (and disposes) the
/// factory-provided connection per statement; pass <c>ownsConnection: false</c>
/// for session-owned connections that must survive across statements (editor
/// orchestration), reading the current connection from a mutable holder so
/// connection switches take effect. When <paramref name="reconnectFactory"/> and
/// <paramref name="isBrokenConnection"/> are provided, a failure before the first
/// chunk is yielded triggers one reconnect and a single statement retry; failures
/// mid-stream surface as-is (rows already yielded cannot be replayed).
/// </summary>
public sealed class RunnerStatementBackend(
    Func<DbConnection> connectionFactory,
    Func<DbConnection, DbCommand>? commandFactory = null,
    Action<DbCommand>? configureCommand = null,
    int chunkSize = 500,
    bool ownsConnection = true,
    Func<Task<DbConnection>>? reconnectFactory = null,
    Func<Exception, bool>? isBrokenConnection = null,
    CommandBehavior? commandBehavior = null) : ISqlExecutionBackend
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
            List<Type>? fieldTypes = null;
            List<short>? scales = null;
            var chunk = new List<IReadOnlyList<object?>>();
            var exhausted = false;
            var zeroFieldAffected = 0;
            var reconnectsUsed = 0;
            var yieldedAny = false;

            while (true)
            {
                // Prime the current result set (retryable only before anything was
                // yielded): open the reader semantics per set and read the first
                // chunk. A broken-connection failure here reconnects once and
                // retries from scratch.
                while (true)
                {
                    try
                    {
                        if (reader is null)
                        {
                            var command = commandFactory?.Invoke(connection) ?? connection.CreateCommand();
                            commands.Add(command);
                            configureCommand?.Invoke(command);
                            command.CommandText = sql;
                            reader = commandBehavior is { } behavior
                                ? await command.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false)
                                : await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                        }

                        if (reader.FieldCount == 0)
                        {
                            zeroFieldAffected = Math.Max(reader.RecordsAffected, 0);
                            break;
                        }

                        names = new List<string>(reader.FieldCount);
                        types = new List<string>(reader.FieldCount);
                        fieldTypes = new List<Type>(reader.FieldCount);
                        for (var i = 0; i < reader.FieldCount; i++)
                        {
                            names.Add(reader.GetName(i));
                            types.Add(reader.GetDataTypeName(i));
                            fieldTypes.Add(SafeGetFieldType(reader, i));
                        }
                        scales = CaptureNumericScales(reader);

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
                        break;
                    }
                    catch (Exception ex) when (!yieldedAny
                        && reconnectsUsed == 0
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
                        fieldTypes = null;
                        scales = null;
                        chunk.Clear();
                        if (ownsConnection)
                            connection.Dispose();
                        connection = await reconnectFactory().ConfigureAwait(false);
                    }
                }

                if (names is null)
                {
                    yield return new SqlExecutionEvent.Batch(statementIndex, sql, [], zeroFieldAffected);
                    yieldedAny = true;
                }
                else
                {
                    // Stream the primed chunk, then the remaining rows of this set.
                    if (chunk.Count > 0 || names is not null)
                    {
                        yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types, fieldTypes, scales);
                        yieldedAny = true;
                        names = null;
                        types = null;
                        fieldTypes = null;
                        scales = null;
                        chunk = new List<IReadOnlyList<object?>>();
                    }

                    int ordinals = reader!.FieldCount;
                    while (!exhausted && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        chunk.Add(ReadRow(reader, ordinals));
                        if (chunk.Count >= size)
                        {
                            yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types, fieldTypes, scales);
                            chunk = new List<IReadOnlyList<object?>>();
                        }
                    }

                    if (chunk.Count > 0)
                    {
                        yield return new SqlExecutionEvent.Batch(statementIndex, sql, chunk, -1, names, types, fieldTypes, scales);
                    }
                }

                if (!await reader!.NextResultAsync(cancellationToken).ConfigureAwait(false))
                    yield break;

                names = null;
                types = null;
                fieldTypes = null;
                scales = null;
                chunk = new List<IReadOnlyList<object?>>();
                exhausted = false;
                zeroFieldAffected = 0;
            }
        }
        finally
        {
            // Dispose must never mask the statement outcome: after a cancel or a
            // broken connection, some drivers (Netezza) drain remaining rows on
            // reader dispose and throw transport errors from the dead socket.
            try
            {
                reader?.Dispose();
            }
            catch (Exception)
            {
                // Swallowed: disposal failure after cancel/failure is expected noise.
            }

            foreach (var command in commands)
            {
                try
                {
                    command.Dispose();
                }
                catch (Exception)
                {
                    // Swallowed, see above.
                }
            }

            if (ownsConnection)
            {
                try
                {
                    connection.Dispose();
                }
                catch (Exception)
                {
                    // Swallowed, see above.
                }
            }
        }
    }

    private static Type SafeGetFieldType(DbDataReader reader, int ordinal)
    {
        try
        {
            return reader.GetFieldType(ordinal) ?? typeof(object);
        }
        catch (Exception)
        {
            return typeof(object);
        }
    }

    private static List<short>? CaptureNumericScales(DbDataReader reader)
    {
        try
        {
            var schemaTable = reader.GetSchemaTable();
            if (schemaTable is null || !schemaTable.Columns.Contains("NumericScale"))
                return null;

            var scales = new List<short>(reader.FieldCount);
            foreach (DataRow row in schemaTable.Rows)
            {
                var value = row["NumericScale"];
                short scale = value is null || value == DBNull.Value
                    ? (short)0
                    : Convert.ToInt16(value, System.Globalization.CultureInfo.InvariantCulture);
                scales.Add(scale);
            }
            return scales.Count == reader.FieldCount ? scales : null;
        }
        catch (Exception)
        {
            return null;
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
