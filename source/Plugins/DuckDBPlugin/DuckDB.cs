using JustyBase.DriverIpc;
using JustyBase.DuckDb.Catalog;
using JustyBase.DuckDb.Ddl;
using JustyBase.DuckDb.Schema;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using System.Data.Common;
using System.Text;

namespace DuckDBPlugin;
public sealed class DuckDB : DatabaseService
{
    public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.DuckDB;

    public DuckDB(DbConnectionOptions options) : base(options)
    {
        AutoCompletDatabaseMode = CurrentAutoCompletDatabaseMode.SchemaTable
            | CurrentAutoCompletDatabaseMode.SchemaOptional
            | CurrentAutoCompletDatabaseMode.DatabaseAndSchemaOptional
            | CurrentAutoCompletDatabaseMode.DatabaseSchemaTable;
        preferDatabaseInCodes = false;
    }

    public override DbConnection GetConnection(string? databaseName, bool pooling = true)
    {
        if (string.IsNullOrEmpty(Ip))
        {
            // DuckDB's current_database() returns a catalog name, which may
            // differ from the file path stored in the connection settings.
            // Reopen the configured file when the schema cache supplies that name.
            var dataSource = string.IsNullOrWhiteSpace(Database) || Database.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
                ? ":memory:?cache=shared"
                : Database;
            // DuckDB engine lives in the justybase-driver-host-duckdb sidecar
            // (Settings -> Database extensions), not in this process.
            Connection = RemoteDbConnection.Connect("duckdb", @$"Data Source={dataSource}");
        }
        else
        {
            databaseName ??= Database;
            Connection = RemoteDbConnection.Connect("duckdb", @$"Data Source={Ip}\{databaseName}.db");
        }

        return Connection;
    }

    protected override string GetSqlTablesAndOtherObjects(string dbName)
    {
        return DuckDbCatalogSql.ObjectsSql;
    }

    protected override string? GetProceduresSql(string database, string objectFilterName)
    {
        // DuckDB has no stored procedures; its functions/macros are not exposed
        // through this driver yet. The previous SQLite query was invalid here.
        return null;
    }

    protected override string? GetViewsSql(string database, string objectFilterName)
    {
        return DuckDbCatalogSql.ViewsSql;
    }

    protected override List<(string, string)> GetDatabases()
    {
        var databases = new List<(string, string)>();
        var con = Connection;
        if (con.State != System.Data.ConnectionState.Open)
        {
            con.Open();
        }
        using var cmd = con.CreateCommand();
        cmd.CommandText = DuckDbCatalogSql.CurrentDatabaseSql;
        var databaseName = cmd.ExecuteScalar() as string;
        if (!string.IsNullOrWhiteSpace(databaseName))
        {
            databases.Add((databaseName, "main"));
        }

        return databases;
    }

    protected override string GetSqlOfColumns(string dbName)
    {
        return DuckDbCatalogSql.ColumnsSql;
    }

    protected override string? GetExternalTableSql(string database)
    {
        // DuckDB external scans are expressed in SELECTs; there is no catalog.
        return null;
    }
    protected override string? GetSynonymSql(string database)
    {
        // DuckDB has no synonym catalog.
        return null;
    }

    public override string GetEmpty(string table, string database, string schema)
        => $"DELETE FROM {GetQuotedTwoOrTreePartName(database, schema, table)};";
    public override async ValueTask GetCreateTableTextStringBuilder(StringBuilder sb, string database, string schema, string tableName, string? overrideTableName = null, string? middleCode = null, string? endingCode = null, List<string>? distOverride = null)
    {
        using var conn = GetConnection(database);
        conn.Open();
        var ddl = await DuckDbSchemaLoader.LoadCreateTableSqlAsync(conn, schema, tableName).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(ddl))
        {
            sb.Append(DuckDbDdlGenerator.EnsureStatement(ddl.Trim()));
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(middleCode))
            sb.AppendLine(middleCode);
        if (!string.IsNullOrWhiteSpace(endingCode))
            sb.AppendLine(endingCode);
    }
}
