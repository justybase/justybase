using System.Data.Common;
using JustyBase.Common.Contracts;
using JustyBase.Core.DataCopy;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.Services.Documents;
using CoreColumn = JustyBase.Core.DataCopy.DataCopyColumn;
using CoreSourceColumn = JustyBase.Core.DataCopy.DataCopySourceColumn;

namespace JustyBase.Services.DataCopy;

public sealed record DataCopyRequest(
    string SourceConnectionName,
    string SourceDatabase,
    string SourceSchema,
    string SourceTable,
    string TargetConnectionName,
    string TargetDatabase,
    string TargetSchema,
    string TargetTable,
    bool CreateTarget,
    bool ReplaceTarget);

public sealed record DataCopyColumn(string SourceName, string TargetName, string SourceType, string TargetType, bool Nullable);

public sealed record DataCopyPreview(
    IReadOnlyList<DataCopyColumn> Columns,
    bool TargetExists,
    string? CreateTableSql,
    IReadOnlyList<string> Warnings);

public sealed record DataCopyResult(long RowsCopied, TimeSpan Elapsed);

/// <summary>
/// Streaming copies between saved connections. Values stay in the host process and
/// every destination value is bound as a parameter, so rows never pass through the UI.
/// The target table can be created from the source column types; existing tables map
/// columns by name. The copy itself runs on the shared
/// <see cref="JustyBase.Core.DataCopy.DataCopyEngine"/>; this service only resolves
/// saved connections to plugin services and reads column metadata through them.
/// </summary>
public sealed class DataCopyService
{
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly IDatabaseServiceResolver _databaseServiceResolver;

    public DataCopyService(
        IGeneralApplicationData generalApplicationData,
        IDatabaseServiceResolver databaseServiceResolver)
    {
        _generalApplicationData = generalApplicationData;
        _databaseServiceResolver = databaseServiceResolver;
    }

    public async Task<DataCopyPreview> PreviewAsync(DataCopyRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);

        var source = Resolve(request.SourceConnectionName);
        var target = Resolve(request.TargetConnectionName);
        var sourceColumns = await Task.Run(
                () => ReadSourceColumns(source, request),
                cancellationToken)
            .ConfigureAwait(false);

        var targetColumns = await Task.Run(
                () => ReadTargetColumns(target, request),
                cancellationToken)
            .ConfigureAwait(false);

        var targetExists = targetColumns.Count > 0;
        var warnings = new List<string>();
        var mapped = MapColumns(sourceColumns, targetColumns, targetExists, warnings);
        string? createSql = null;
        if (!targetExists && request.CreateTarget)
        {
            createSql = DataCopySqlBuilder.BuildCreateTable(
                request.TargetSchema,
                request.TargetTable,
                sourceColumns,
                target.DatabaseType,
                target.QuoteNameIfNeeded);
        }
        else if (!targetExists)
        {
            warnings.Add("The target table does not exist. Enable Create target table to create it.");
        }

        return new DataCopyPreview(mapped, targetExists, createSql, warnings);
    }

    public async Task<DataCopyResult> CopyAsync(
        DataCopyRequest request,
        Action<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        if (string.Equals(request.SourceConnectionName, request.TargetConnectionName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Choose two different saved connections for a data copy.");
        }

        var source = Resolve(request.SourceConnectionName);
        var target = Resolve(request.TargetConnectionName);
        var started = System.Diagnostics.Stopwatch.StartNew();

        return await Task.Run(async () =>
        {
            using var sourceConnection = source.GetConnection(request.SourceDatabase);
            sourceConnection.Open();
            using var targetConnection = target.GetConnection(request.TargetDatabase);
            targetConnection.Open();

            var sourceColumns = ReadSourceColumns(source, request, sourceConnection);
            if (sourceColumns.Count == 0)
            {
                throw new InvalidOperationException("The source query returned no columns.");
            }

            var targetColumns = ReadTargetColumns(target, request);
            var targetExists = targetColumns.Count > 0;
            var warnings = new List<string>();
            var mapped = MapColumns(sourceColumns, targetColumns, targetExists, warnings);
            if (mapped.Count == 0)
            {
                throw new InvalidOperationException(
                    "No source column matches a target column by name. Add matching columns or let the copy create the table.");
            }

            // For a to-be-created target, column types go through the portable type map
            // (the engine creates the table from TargetType verbatim).
            var targetKind = target.DatabaseType.ToEngineKind();
            IReadOnlyList<CoreColumn> coreColumns = mapped
                .Select(column => new CoreColumn(
                    column.SourceName,
                    column.TargetName,
                    column.SourceType,
                    targetExists ? column.TargetType : DataCopySqlBuilder.MapType(column.SourceType, target.DatabaseType),
                    column.Nullable))
                .ToArray();

            string sourceSql =
                $"SELECT * FROM {DataCopySqlBuilder.Qualify(source.QuoteNameIfNeeded, request.SourceSchema, request.SourceTable)}";

            using var sourceCommand = source.CreateCommandFromConnection(sourceConnection);
            sourceCommand.CommandText = sourceSql;
            sourceCommand.CommandTimeout = 0;
            using var reader = sourceCommand.ExecuteReader();

            long copied = await DataCopyEngine.CopyAsync(
                reader,
                targetConnection,
                coreColumns,
                DataCopyMapping.FindSourceOrdinals(reader, coreColumns),
                conversions: null,
                new DataCopyCopyOptions
                {
                    TargetKind = targetKind,
                    TargetSchema = request.TargetSchema,
                    TargetTable = request.TargetTable,
                    TargetExists = targetExists,
                    CreateTarget = request.CreateTarget,
                    ReplaceTarget = request.ReplaceTarget,
                    ReplaceMode = DataCopyReplaceMode.DeleteRows,
                    TransactionMode = DataCopyTransactionMode.Required,
                    Quote = target.QuoteNameIfNeeded,
                    ProgressStride = 250,
                    ReportFinalProgress = true,
                    Progress = n => { progress?.Invoke(n); return Task.CompletedTask; },
                },
                cancellationToken).ConfigureAwait(false);

            return new DataCopyResult(copied, started.Elapsed);
        }, cancellationToken).ConfigureAwait(false);
    }

    private IDatabaseService Resolve(string connectionName)
    {
        var service = _databaseServiceResolver.GetDatabaseService(_generalApplicationData, connectionName);
        return service ?? throw new InvalidOperationException($"Connection '{connectionName}' is not available.");
    }

    private static IReadOnlyList<DataCopyColumn> ReadSourceColumns(IDatabaseService source, DataCopyRequest request)
    {
        using var connection = source.GetConnection(request.SourceDatabase);
        connection.Open();
        return ReadSourceColumns(source, request, connection);
    }

    private static IReadOnlyList<DataCopyColumn> ReadSourceColumns(
        IDatabaseService source,
        DataCopyRequest request,
        DbConnection connection)
    {
        var columns = source.GetColumns(request.SourceDatabase, request.SourceSchema, request.SourceTable, "").ToArray();
        if (columns.Length > 0)
        {
            return columns
                .Select(column => new DataCopyColumn(
                    column.Name,
                    column.Name,
                    column.FullTypeName,
                    column.FullTypeName,
                    !column.ColumnNotNull))
                .ToArray();
        }

        using var command = source.CreateCommandFromConnection(connection);
        command.CommandText =
            $"SELECT * FROM {DataCopySqlBuilder.Qualify(source.QuoteNameIfNeeded, request.SourceSchema, request.SourceTable)} WHERE 1 = 0";
        using var reader = command.ExecuteReader(System.Data.CommandBehavior.SchemaOnly);
        var inferred = new List<DataCopyColumn>();
        for (var index = 0; index < reader.FieldCount; index++)
        {
            var type = reader.GetFieldType(index);
            inferred.Add(new DataCopyColumn(
                reader.GetName(index),
                reader.GetName(index),
                type.Name,
                type.Name,
                true));
        }

        return inferred;
    }

    private static IReadOnlyList<DatabaseColumn> ReadTargetColumns(IDatabaseService target, DataCopyRequest request)
    {
        bool exists = target
            .GetDbObjects(request.TargetDatabase, request.TargetSchema, request.TargetTable, TypeInDatabaseEnum.Table)
            .Any(item => string.Equals(item.Name, request.TargetTable, StringComparison.OrdinalIgnoreCase));
        if (!exists)
        {
            return [];
        }

        return target.GetColumns(request.TargetDatabase, request.TargetSchema, request.TargetTable, "").ToArray();
    }

    private static IReadOnlyList<DataCopyColumn> MapColumns(
        IReadOnlyList<DataCopyColumn> sourceColumns,
        IReadOnlyList<DatabaseColumn> targetColumns,
        bool targetExists,
        List<string> warnings)
    {
        var coreSource = sourceColumns
            .Select((column, index) => new CoreSourceColumn(index, column.SourceName, column.SourceType, column.Nullable))
            .ToArray();
        var coreTarget = targetColumns
            .Select((column, index) => new CoreSourceColumn(index, column.Name, column.FullTypeName, !column.ColumnNotNull))
            .ToArray();

        return DataCopyMapping.MapColumnsByName(coreSource, coreTarget, targetExists, warnings)
            .Select(column => new DataCopyColumn(
                column.SourceName, column.TargetName, column.SourceType, column.TargetType, column.Nullable))
            .ToArray();
    }

    private static void Validate(DataCopyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SourceConnectionName)
            || string.IsNullOrWhiteSpace(request.TargetConnectionName)
            || string.IsNullOrWhiteSpace(request.SourceTable)
            || string.IsNullOrWhiteSpace(request.TargetTable))
        {
            throw new ArgumentException("Source and target connections and table names are required.", nameof(request));
        }
    }
}

/// <summary>
/// Avalonia facade over the shared <see cref="JustyBase.Core.DataCopy.DataCopySqlBuilder"/>:
/// keeps the <see cref="DatabaseTypeEnum"/>-shaped signatures existing callers/tests use,
/// converting the engine kind onto the shared Core model.
/// </summary>
public static class DataCopySqlBuilder
{
    public static string Qualify(Func<string, string> quote, string schema, string table)
        => JustyBase.Core.DataCopy.DataCopySqlBuilder.Qualify(quote, schema, table);

    public static string BuildCreateTable(
        string schema,
        string table,
        IReadOnlyList<DataCopyColumn> columns,
        DatabaseTypeEnum targetType,
        Func<string, string> quote)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var kind = targetType.ToEngineKind();
        var coreColumns = columns
            .Select(column => new CoreColumn(
                column.SourceName,
                column.SourceName,
                column.SourceType,
                JustyBase.Core.DataCopy.DataCopySqlBuilder.MapType(column.SourceType, kind),
                column.Nullable))
            .ToArray();
        return JustyBase.Core.DataCopy.DataCopySqlBuilder.BuildCreateTable(schema, table, coreColumns, quote);
    }

    public static string BuildInsert(
        string schema,
        string table,
        IReadOnlyList<DataCopyColumn> columns,
        DatabaseTypeEnum targetType,
        Func<string, string> quote)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var coreColumns = columns
            .Select(column => new CoreColumn(
                column.SourceName, column.TargetName, column.SourceType, column.TargetType, column.Nullable))
            .ToArray();
        return JustyBase.Core.DataCopy.DataCopySqlBuilder.BuildInsert(
            schema, table, coreColumns, targetType.ToEngineKind(), quote);
    }

    /// <summary>Maps a source column type to a portable target type (see the shared builder).</summary>
    public static string MapType(string sourceType, DatabaseTypeEnum targetType)
        => JustyBase.Core.DataCopy.DataCopySqlBuilder.MapType(sourceType, targetType.ToEngineKind());
}
