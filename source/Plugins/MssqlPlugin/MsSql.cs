using JustyBase.MsSql.Ddl;
using JustyBase.MsSql.Models;
using JustyBase.MsSql.Schema;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using Microsoft.Data.SqlClient;
using System.Data.Common;
using System.Text;


namespace MssqlPlugin;

/// <summary>
/// SQL Server driver plugin. Catalog/DDL logic lives in the shared
/// <c>JustyBase.MsSql</c> library (same components the desktop host uses);
/// this class only adapts connection options and plugin-base contracts.
/// </summary>
public sealed class MsSql : DatabaseService
{
    public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.MsSqlTrusted;

    public MsSql(DbConnectionOptions options) : base(options)
    {
        AutoCompletDatabaseMode = CurrentAutoCompletDatabaseMode.SchemaTable
            | CurrentAutoCompletDatabaseMode.SchemaOptional
            | CurrentAutoCompletDatabaseMode.DatabaseAndSchemaOptional
            | CurrentAutoCompletDatabaseMode.DatabaseSchemaTable;
    }


    public override DbConnection GetConnection(string? databaseName, bool pooling = true)
    {
        databaseName ??= Database;

        var cb = new SqlConnectionStringBuilder
        {
            DataSource = BuildDataSource(),
            ConnectTimeout = 15,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = true,
            Pooling = pooling,
        };
        if (!string.IsNullOrWhiteSpace(databaseName))
            cb.InitialCatalog = databaseName;
        if (string.IsNullOrWhiteSpace(Username))
        {
            cb.IntegratedSecurity = true;
        }
        else
        {
            cb.UserID = Username;
            cb.Password = Password;
        }

        Connection = new SqlConnection(cb.ConnectionString);
        return Connection;
    }

    private string BuildDataSource()
    {
        int index = Ip.IndexOf(':');
        if (index != -1 && int.TryParse(Ip[(index + 1)..], out _))
            return $"{Ip[..index]},{Ip[(index + 1)..]}";
        return Ip.Contains(',') ? Ip : $"{Ip},{Port}";
    }

    public override IEnumerable<DatabaseForeignKey> GetForeignKeys(string database, string schema, string? table)
    {
        var rows = new List<(string Name, string Table, string Column, string ReferencedTable, string ReferencedColumn, string? ReferencedDatabase, string? ReferencedSchema)>();
        using var con = GetConnection(database);
        con.Open();

        using var cmd = con.CreateCommand();
        cmd.CommandText = JustyBase.MsSql.Catalog.MsSqlCatalogSql.ForeignKeysSql;

        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
        {
            rows.Add((rdr.GetString(0), rdr.GetString(2), rdr.GetString(3), rdr.GetString(5), rdr.GetString(6),
                null, rdr.GetValue(4) as string));
        }

        return BuildForeignKeys(rows);
    }

    public override async ValueTask GetCreateTableTextStringBuilder(StringBuilder sb, string database, string schema, string tableName, string? overrideTableName = null, string? middleCode = null, string? endingCode = null, List<string>? distOverride = null)
    {
        using var con = GetConnection(database);
        con.Open();
        var snapshot = await MsSqlSchemaLoader.LoadCatalogAsync(con, database).ConfigureAwait(false);
        var table = snapshot.Tables.FirstOrDefault(t =>
            t.Kind is MsSqlObjectKind.Table &&
            string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(schema) || string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase)));

        MsSqlSchemaTable? model = table;
        if (model is not null && model.Columns is null)
        {
            var columns = await MsSqlSchemaLoader.HydrateColumnsAsync(con, model.Schema, model.Name).ConfigureAwait(false);
            model = model with { Columns = columns };
        }

        if (model is null)
        {
            sb.Append("-- SQL Server table ").Append(tableName).AppendLine(" was not found in the catalog.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(overrideTableName))
            model = model with { Name = overrideTableName };
        sb.Append(MsSqlDdlGenerator.CreateTable(model));
        sb.AppendLine(";");
        if (!string.IsNullOrWhiteSpace(middleCode))
            sb.AppendLine(middleCode);
        if (!string.IsNullOrWhiteSpace(endingCode))
            sb.AppendLine(endingCode);
    }

    protected override List<(string databaseName, string defaultSchema)> GetDatabases()
    {
        var databases = new List<(string, string)>();
        using var con = GetConnection(Database);
        con.Open();

        using var cmd = con.CreateCommand();
        cmd.CommandText = JustyBase.MsSql.Catalog.MsSqlCatalogSql.DatabasesSql;
        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
            databases.Add((rdr.GetString(0), DefaultDatabaseSchema));

        return databases;
    }

    protected override string DefaultDatabaseSchema => "dbo";

    protected override string? GetExternalTableSql(string database)
    {
        // SQL Server has no external-table catalog equivalent in this driver.
        return null;
    }

    protected override string? GetProceduresSql(string database, string objectFilterName)
    {
        var escapedFilter = EscapeSqlLiteral(objectFilterName ?? string.Empty);
        var filterCondition = string.IsNullOrWhiteSpace(escapedFilter)
            ? string.Empty
            : $"AND o.name LIKE '%{escapedFilter}%'";

        return
            $$"""
            SELECT
                s.name AS procedure_schema,
                m.definition AS routine_definition,
                o.object_id AS id,
                NULL AS returns,
                CAST(0 AS bit) AS executedasowner,
                NULL AS description,
                s.name + '.' + o.name AS procedure_signature,
                NULL AS arguments,
                NULL AS language
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.sql_modules m ON m.object_id = o.object_id
            WHERE o.type IN ('P', 'X', 'FN', 'IF', 'TF')
              AND o.is_ms_shipped = 0
              {{filterCondition}}
            ORDER BY s.name, o.name;
            """;
    }

    protected override string GetSqlOfColumns(string dbName)
    {
        return """
            SELECT
                DENSE_RANK() OVER (ORDER BY s.name, o.name) AS REF_ID
                , c.name AS COLUMN_NAME
                , NULL AS COLUMN_COMMENT
                , t.name AS COLUMN_TYPE
                , CASE WHEN c.is_nullable = 1 THEN 0 ELSE 1 END AS IS_NOT_NULL
                , dc.definition AS COLUMN_DEFAULT
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            JOIN sys.columns c ON c.object_id = o.object_id
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            OUTER APPLY (
                SELECT TOP (1) d.definition
                FROM sys.default_constraints d
                WHERE d.parent_object_id = o.object_id AND d.parent_column_id = c.column_id
            ) dc
            WHERE o.is_ms_shipped = 0 AND o.type IN ('U', 'V')
            ORDER BY s.name, o.name, c.column_id;
            """;
    }

    protected override string GetSqlTablesAndOtherObjects(string dbName)
    {
        return
            """
            SELECT
                DENSE_RANK() OVER (ORDER BY s.name, o.name) AS REF_ID
                , o.name AS TABLE_NAME
                , '' AS TABLE_COMMENT
                , s.name AS TABLE_SCHEMA
                , CASE o.type
                    WHEN 'V' THEN 'VIEW'
                    WHEN 'P' THEN 'PROCEDURE'
                    WHEN 'FN' THEN 'FUNCTION'
                    WHEN 'IF' THEN 'FUNCTION'
                    WHEN 'TF' THEN 'FUNCTION'
                    WHEN 'TR' THEN 'TRIGGER'
                    WHEN 'SO' THEN 'SEQUENCE'
                    ELSE 'TABLE'
                  END AS TABLE_TYPE
                , '' AS OWNER
                , o.create_date AS CREATEDATETIME
                , DB_NAME() AS TABLE_CATALOG
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE o.is_ms_shipped = 0
              AND o.type IN ('U', 'V', 'P', 'X', 'FN', 'IF', 'TF', 'TR', 'SO');
            """;
    }

    protected override string? GetSynonymSql(string database)
    {
        // Synonyms are not surfaced by this driver yet; the host hides the group.
        return null;
    }

}
