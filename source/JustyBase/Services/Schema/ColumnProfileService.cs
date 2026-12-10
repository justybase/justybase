using System.Data.Common;
using System.Globalization;
using System.Text;
using JustyBase.Common.Contracts;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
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

    public ColumnProfileService(
        IDatabaseServiceResolver resolver,
        IGeneralApplicationData generalApplicationData)
    {
        _resolver = resolver;
        _generalApplicationData = generalApplicationData;
    }

    public async Task<IReadOnlyList<ColumnProfileRow>> LoadProfileAsync(
        string connectionName,
        string database,
        string schema,
        string table)
    {
        IDatabaseService service = ResolveService(connectionName);
        return await Task.Run(() => LoadProfileCore(service, database, schema, table));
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
        return await Task.Run(() => LoadTopValuesCore(service, database, schema, table, columnName, count));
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

    private IReadOnlyList<ColumnProfileRow> LoadProfileCore(
        IDatabaseService service,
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

        string tableRef = QualifyTable(service.QuoteNameIfNeeded, schema, table);
        string sql = BuildProfileSql(tableRef, columns.Select(c => service.QuoteNameIfNeeded(c.Name)).ToArray());

        using DbConnection connection = OpenConnection(service, database);
        using DbCommand command = CreateCommand(service, connection, sql);
        using DbDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException($"Profiling '{table}' returned no statistics row.");
        }

        long rowCount = GetInt64(reader, "__row_count");
        var rows = new List<ColumnProfileRow>(columns.Count);
        for (int i = 0; i < columns.Count; i++)
        {
            long nonNull = GetInt64(reader, $"__nn_{i}");
            long distinct = GetInt64(reader, $"__dc_{i}");
            double nullPercent = rowCount == 0 ? 0 : (rowCount - nonNull) * 100.0 / rowCount;
            rows.Add(new ColumnProfileRow(
                columns[i].Name,
                columns[i].FullTypeName,
                rowCount,
                nonNull,
                distinct,
                nullPercent,
                GetText(reader, $"__min_{i}"),
                GetText(reader, $"__max_{i}")));
        }

        return rows;
    }

    private IReadOnlyList<ColumnProfileTopValue> LoadTopValuesCore(
        IDatabaseService service,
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

        using DbConnection connection = OpenConnection(service, database);
        using DbCommand command = CreateCommand(service, connection, sql);
        using DbDataReader reader = command.ExecuteReader();
        var rows = new List<ColumnProfileTopValue>();
        while (reader.Read())
        {
            rows.Add(new ColumnProfileTopValue(GetText(reader, "__value"), GetInt64(reader, "__cnt")));
        }

        return rows;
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

    private static long GetInt64(DbDataReader reader, string columnName)
    {
        object? value = GetValue(reader, columnName);
        return value is null ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static string GetText(DbDataReader reader, string columnName)
    {
        object? value = GetValue(reader, columnName);
        return value is null ? "(null)" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "(null)";
    }

    private static object? GetValue(DbDataReader reader, string columnName)
    {
        int ordinal = reader.GetOrdinal(columnName);
        object? value = reader.GetValue(ordinal);
        return value is DBNull ? null : value;
    }
}
