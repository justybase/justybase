using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginCommon.Safety;
using JustyBase.Services.Audit;
using JustyBase.Services.Documents;

namespace JustyBase.Services.Schema;

/// <summary>Per-column statistics of one table (top values are loaded on demand).</summary>
public sealed record ColumnProfileRow(
    string ColumnName,
    string DataType,
    long RowCount,
    long NonNullCount,
    long DistinctCount,
    double NullPercent,
    string MinValue,
    string MaxValue)
{
    public string NullPercentText => NullPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";

    public string DistinctCountText => DistinctCount.ToString("N0", CultureInfo.InvariantCulture);
}

public sealed record ColumnProfileTopValue(string ValueText, long Count);

/// <summary>
/// Profile result: statistics for the profileable columns plus the names of
/// columns skipped because their type cannot answer COUNT(DISTINCT)/MIN/MAX
/// (JSON, XML, LOB, geometry, ...). One unsupported column must not hide the
/// statistics of the rest of the table.
/// </summary>
public sealed record ColumnProfileResult(
    IReadOnlyList<ColumnProfileRow> Rows,
    IReadOnlyList<string> SkippedColumns);

/// <summary>
/// Table column profiler: one aggregate pass over the table
/// (COUNT / COUNT DISTINCT / MIN / MAX per column), plus on-demand top-value
/// lists per column. SQL is generated from catalog column names quoted through
/// the driver's own <c>QuoteNameIfNeeded</c>; execution requires the engine's
/// <c>SupportsColumnProfile</c> capability (no COUNT(DISTINCT) on Access).
/// </summary>
public sealed class ColumnProfileService
{
    private readonly IDatabaseServiceResolver _resolver;
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly IAuditService? _auditService;

    public ColumnProfileService(
        IDatabaseServiceResolver resolver,
        IGeneralApplicationData generalApplicationData,
        IAuditService? auditService = null)
    {
        _resolver = resolver;
        _generalApplicationData = generalApplicationData;
        _auditService = auditService;
    }

    public async Task<ColumnProfileResult> LoadProfileAsync(
        string connectionName,
        string database,
        string schema,
        string table)
    {
        IDatabaseService service = ResolveService(connectionName);
        return await Task.Run(() => LoadProfileCoreAsync(service, connectionName, database, schema, table));
    }

    public async Task<IReadOnlyList<ColumnProfileTopValue>> LoadTopValuesAsync(
        string connectionName,
        string database,
        string schema,
        string table,
        string columnName,
        int count = 10)
    {
        IDatabaseService service = ResolveService(connectionName);
        return await Task.Run(() => LoadTopValuesCoreAsync(service, connectionName, database, schema, table, columnName, count));
    }

    /// <summary>Aggregate SQL for the profile pass; columns must already be driver-quoted.</summary>
    public static string BuildProfileSql(string tableRef, IReadOnlyList<string> quotedColumns)
    {
        var builder = new StringBuilder();
        builder.Append("SELECT COUNT(*) AS \"__row_count\"");
        for (int i = 0; i < quotedColumns.Count; i++)
        {
            string column = quotedColumns[i];
            builder.Append($", COUNT({column}) AS \"__nn_{i}\"");
            builder.Append($", COUNT(DISTINCT {column}) AS \"__dc_{i}\"");
            builder.Append($", MIN({column}) AS \"__min_{i}\"");
            builder.Append($", MAX({column}) AS \"__max_{i}\"");
        }

        builder.Append(" FROM ").Append(tableRef);
        return builder.ToString();
    }

    /// <summary>Top-values SQL; Oracle/Db2 use FETCH FIRST, the rest LIMIT.</summary>
    public static string BuildTopValuesSql(
        string tableRef,
        string quotedColumn,
        DatabaseTypeEnum databaseType,
        int count = 10)
    {
        string limit = databaseType is DatabaseTypeEnum.Oracle or DatabaseTypeEnum.DB2
            ? $" FETCH FIRST {count} ROWS ONLY"
            : $" LIMIT {count}";
        return $"SELECT {quotedColumn} AS \"__value\", COUNT(*) AS \"__cnt\" FROM {tableRef} "
            + $"GROUP BY {quotedColumn} ORDER BY COUNT(*) DESC{limit}";
    }

    /// <summary>Schema.table reference quoted part by part (database is the session's current one).</summary>
    public static string QualifyTable(Func<string, string> quote, string? schema, string table)
    {
        ArgumentNullException.ThrowIfNull(quote);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(schema))
        {
            parts.Add(quote(schema));
        }

        parts.Add(quote(table));
        return string.Join(".", parts);
    }

    /// <summary>
    /// True when the type can participate in COUNT(DISTINCT)/MIN/MAX. JSON,
    /// XML, LOB and spatial types have no equality or ordering operators on at
    /// least one supported engine, so profiling them would fail the whole query.
    /// </summary>
    public static bool IsProfileableType(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return true;
        }

        string type = typeName.Trim().ToLowerInvariant();
        int parenthesis = type.IndexOf('(');
        if (parenthesis >= 0)
        {
            type = type[..parenthesis].Trim();
        }

        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            type = type[..^2].Trim();
        }

        return type switch
        {
            "json" or "xml" or "xmltype" => false,
            "clob" or "nclob" or "blob" or "bfile" or "image" or "ntext" => false,
            "long" or "long raw" => false,
            "geometry" or "geography" or "raster" or "sdo_geometry" => false,
            _ => true
        };
    }

    private async Task<ColumnProfileResult> LoadProfileCoreAsync(
        IDatabaseService service,
        string connectionName,
        string database,
        string schema,
        string table)
    {
        List<DatabaseColumn> columns = service.GetColumns(database, schema, table, string.Empty)
            .Where(static c => !c.IsHidden)
            .ToList();
        if (columns.Count == 0)
        {
            throw new InvalidOperationException($"Table '{table}' has no readable columns.");
        }

        var profileColumns = new List<DatabaseColumn>(columns.Count);
        var skippedColumns = new List<string>();
        foreach (DatabaseColumn column in columns)
        {
            if (IsProfileableType(column.FullTypeName))
            {
                profileColumns.Add(column);
            }
            else
            {
                skippedColumns.Add(column.Name);
            }
        }

        if (profileColumns.Count == 0)
        {
            throw new InvalidOperationException(
                $"Table '{table}' has no columns that support COUNT(DISTINCT)/MIN/MAX "
                + $"(skipped: {string.Join(", ", skippedColumns)}).");
        }

        string tableRef = QualifyTable(service.QuoteNameIfNeeded, schema, table);
        string sql = BuildProfileSql(tableRef, profileColumns.Select(c => service.QuoteNameIfNeeded(c.Name)).ToArray());
        string correlationId = Guid.NewGuid().ToString("N");
        var stopwatch = Stopwatch.StartNew();

        void Audit(string outcome, long durationMs, string? error)
            => _auditService?.Record(new AuditEventDraft(
                AuditActors.User,
                connectionName,
                database,
                service.DatabaseType.ToString(),
                SqlStatementClass.Read,
                sql,
                durationMs,
                outcome,
                ErrorMessage: error,
                CorrelationId: correlationId));

        try
        {
            var result = await RunnerStatementExecutor.ExecuteAsync(
                () => OpenConnection(service, database),
                sql,
                commandFactory: connection => CreateCommand(service, connection, sql)).ConfigureAwait(false);
            if (result.Rows.Count == 0)
            {
                throw new InvalidOperationException($"Profiling '{table}' returned no statistics row.");
            }

            long rowCount = GetInt64(result, 0, "__row_count");
            var rows = new List<ColumnProfileRow>(profileColumns.Count);
            for (int i = 0; i < profileColumns.Count; i++)
            {
                long nonNull = GetInt64(result, 0, $"__nn_{i}");
                long distinct = GetInt64(result, 0, $"__dc_{i}");
                double nullPercent = rowCount == 0 ? 0 : (rowCount - nonNull) * 100.0 / rowCount;
                rows.Add(new ColumnProfileRow(
                    profileColumns[i].Name,
                    profileColumns[i].FullTypeName,
                    rowCount,
                    nonNull,
                    distinct,
                    nullPercent,
                    GetText(result, 0, $"__min_{i}"),
                    GetText(result, 0, $"__max_{i}")));
            }

            Audit(AuditOutcomes.Success, stopwatch.ElapsedMilliseconds, null);
            return new ColumnProfileResult(rows, skippedColumns);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Audit(AuditOutcomes.Failed, stopwatch.ElapsedMilliseconds, ex.Message);
            throw;
        }
    }

    private async Task<List<ColumnProfileTopValue>> LoadTopValuesCoreAsync(
        IDatabaseService service,
        string connectionName,
        string database,
        string schema,
        string table,
        string columnName,
        int count)
    {
        string tableRef = QualifyTable(service.QuoteNameIfNeeded, schema, table);
        string sql = BuildTopValuesSql(
            tableRef,
            service.QuoteNameIfNeeded(columnName),
            service.DatabaseType,
            Math.Clamp(count, 1, 100));
        string correlationId = Guid.NewGuid().ToString("N");
        var stopwatch = Stopwatch.StartNew();

        void Audit(string outcome, long durationMs, string? error)
            => _auditService?.Record(new AuditEventDraft(
                AuditActors.User,
                connectionName,
                database,
                service.DatabaseType.ToString(),
                SqlStatementClass.Read,
                sql,
                durationMs,
                outcome,
                ErrorMessage: error,
                CorrelationId: correlationId));

        try
        {
            var result = await RunnerStatementExecutor.ExecuteAsync(
                () => OpenConnection(service, database),
                sql,
                commandFactory: connection => CreateCommand(service, connection, sql)).ConfigureAwait(false);
            var rows = new List<ColumnProfileTopValue>(result.Rows.Count);
            for (var i = 0; i < result.Rows.Count; i++)
            {
                rows.Add(new ColumnProfileTopValue(GetText(result, i, "__value"), GetInt64(result, i, "__cnt")));
            }

            Audit(AuditOutcomes.Success, stopwatch.ElapsedMilliseconds, null);
            return rows;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Audit(AuditOutcomes.Failed, stopwatch.ElapsedMilliseconds, ex.Message);
            throw;
        }
    }

    private IDatabaseService ResolveService(string connectionName)
        => _resolver.GetDatabaseService(_generalApplicationData, connectionName)
           ?? throw new InvalidOperationException($"Connection '{connectionName}' is not available.");

    private static DbConnection OpenConnection(IDatabaseService service, string database)
    {
        DbConnection connection = service.GetConnection(database, pooling: false);
        service.ChangeDatabaseIfNeeded(connection, database);
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        if (service is IDatabaseConnectionConfigurator configurator)
        {
            configurator.ConfigureOpenConnection(connection);
        }

        return connection;
    }

    private static DbCommand CreateCommand(IDatabaseService service, DbConnection connection, string sql)
    {
        DbCommand command = service.CreateCommandFromConnection(connection);
        command.CommandText = sql;
        command.CommandTimeout = 300;
        return command;
    }

    private static long GetInt64(RunnerQueryResult result, int rowIndex, string columnName)
    {
        object? value = GetValue(result, rowIndex, columnName);
        return value is null ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static string GetText(RunnerQueryResult result, int rowIndex, string columnName)
    {
        object? value = GetValue(result, rowIndex, columnName);
        return value is null ? "(null)" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "(null)";
    }

    private static object? GetValue(RunnerQueryResult result, int rowIndex, string columnName)
    {
        int ordinal = -1;
        for (var i = 0; i < result.Columns.Count; i++)
        {
            if (string.Equals(result.Columns[i], columnName, StringComparison.OrdinalIgnoreCase))
            {
                ordinal = i;
                break;
            }
        }
        if (ordinal < 0)
        {
            throw new IndexOutOfRangeException(columnName);
        }

        var row = result.Rows[rowIndex];
        return ordinal < row.Length ? row[ordinal] : null;
    }
}
