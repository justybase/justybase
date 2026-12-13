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
/// <see cref="ISqlExecutionBackend"/> over an ADO.NET connection factory: the Avalonia
/// flavor of the shared <see cref="DbConnectionStatementBackend"/> (core streaming,
/// reconnect-once priming, multi-result batches with field types/scales, and
/// dispose-hardening all live in <c>JustyBase.Core</c> now; this type only pins the
/// constructor shape the editor orchestration already used).
/// </summary>
public sealed class RunnerStatementBackend(
    Func<DbConnection> connectionFactory,
    Func<DbConnection, DbCommand>? commandFactory = null,
    Action<DbCommand>? configureCommand = null,
    int chunkSize = 500,
    bool ownsConnection = true,
    Func<Task<DbConnection>>? reconnectFactory = null,
    Func<Exception, bool>? isBrokenConnection = null,
    CommandBehavior? commandBehavior = null)
    : DbConnectionStatementBackend(connectionFactory, CreateOptions(
        commandFactory, configureCommand, chunkSize, ownsConnection, reconnectFactory, isBrokenConnection, commandBehavior))
{
    private static DbConnectionStatementBackendOptions CreateOptions(
        Func<DbConnection, DbCommand>? commandFactory,
        Action<DbCommand>? configureCommand,
        int chunkSize,
        bool ownsConnection,
        Func<Task<DbConnection>>? reconnectFactory,
        Func<Exception, bool>? isBrokenConnection,
        CommandBehavior? commandBehavior) => new()
    {
        CommandFactory = commandFactory,
        ConfigureCommand = configureCommand,
        ChunkSize = chunkSize,
        OwnsConnection = ownsConnection,
        ReconnectFactory = reconnectFactory,
        IsBrokenConnection = isBrokenConnection,
        CommandBehavior = commandBehavior,
    };
}
