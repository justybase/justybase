using JustyBase.MySql.Catalog;
using JustyBase.MySql.Ddl;
using JustyBase.MySql.Schema;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.DriverIpc;
using JustyBase.PluginDatabaseBase.Database;
using System.Data.Common;
using System.Text;


namespace MySqlPlugin;

public sealed class MySql : DatabaseService
{
    public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.MySql;

    public MySql(DbConnectionOptions options) : base(options)
    {
        AutoCompletDatabaseMode = CurrentAutoCompletDatabaseMode.SchemaTable
            | CurrentAutoCompletDatabaseMode.SchemaOptional
            | CurrentAutoCompletDatabaseMode.DatabaseAndSchemaOptional
            | CurrentAutoCompletDatabaseMode.DatabaseSchemaTable;
        preferDatabaseInCodes = false;
    }


    public override DbConnection GetConnection(string? databaseName, bool pooling = true)
    {
        databaseName ??= Database;

        // The MySQL driver itself runs out-of-process in the
        // justybase-driver-host-mysql sidecar (Settings -> Database extensions);
        // the connection string is built by hand because the host no longer
        // references any MySQL ADO.NET assembly. MySqlConnector (inside the
        // sidecar) accepts these key names and SslMode enum names verbatim.
        static string Q(string value) =>
            value.Contains(';') || value.Contains('=') || value.Contains('"') || value.Trim() != value
                ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
                : value;

        string server;
        string port;
        int index = Ip.IndexOf(':');
        if (index != -1)
        {
            server = Ip[..index];
            port = Ip[(index + 1)..];
        }
        else
        {
            server = Ip;
            port = Port;
        }

        var parts = new List<string>
        {
            $"Server={Q(server)}",
            $"Port={port}",
        };
        if (!string.IsNullOrWhiteSpace(databaseName)) parts.Add($"Database={Q(databaseName)}");
        parts.Add($"User ID={Q(Username)}");
        parts.Add($"Password={Q(Password)}");
        parts.Add("Pooling=false");
        if (!string.IsNullOrWhiteSpace(SslMode))
        {
            var mapped = SslMode.Trim().ToLowerInvariant() switch
            {
                "disable" => "Disabled",
                "prefer" => "Preferred",
                "require" => "Required",
                "verifyca" => "VerifyCA",
                "verifyfull" => "VerifyFull",
                _ => null,
            };
            if (mapped is not null)
            {
                parts.Add($"SslMode={mapped}");
            }
        }

        Connection = RemoteDbConnection.Connect("mysql", string.Join(';', parts));

        return Connection;
    }

    public override IEnumerable<DatabaseForeignKey> GetForeignKeys(string database, string schema, string? table)
    {
        var rows = new List<(string Name, string Table, string Column, string ReferencedTable, string ReferencedColumn, string? ReferencedDatabase, string? ReferencedSchema)>();
        using var con = GetConnection(database);
        con.Open();

        using var cmd = con.CreateCommand();
        cmd.CommandText = MySqlCatalogSql.ForeignKeysSql(schema ?? string.Empty,
            string.IsNullOrWhiteSpace(table) ? null : table);

        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
        {
            // MySQL schemas are databases; the referenced schema is the referenced database.
            rows.Add((rdr.GetString(0), rdr.GetString(1), rdr.GetString(2), rdr.GetString(3), rdr.GetString(4),
                null, rdr.GetValue(5) as string));
        }

        return BuildForeignKeys(rows);
    }

    public override async ValueTask GetCreateTableTextStringBuilder(StringBuilder sb, string database, string schema, string tableName, string? overrideTableName = null, string? middleCode = null, string? endingCode = null, List<string>? distOverride = null)
    {
        // Server-rendered DDL via the shared loader (SHOW CREATE TABLE). A direct
        // call without a reachable server must not crash the caller.
        try
        {
            using var con = GetConnection(database);
            con.Open();
            var ddl = await MySqlSchemaLoader.LoadCreateTableSqlAsync(con, schema, tableName).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(ddl))
            {
                sb.AppendLine(MySqlDdlGenerator.EnsureStatement(ddl.Trim()));
                if (!string.IsNullOrWhiteSpace(middleCode))
                    sb.AppendLine(middleCode);
                if (!string.IsNullOrWhiteSpace(endingCode))
                    sb.AppendLine(endingCode);
                return;
            }
        }
        catch (Exception ex)
        {
            sb.Append("-- MySQL DDL for ").Append(tableName)
                .Append(" could not be read: ").AppendLine(ex.Message);
            return;
        }

        sb.Append("-- MySQL DDL for ").Append(tableName)
            .AppendLine(" could not be read; create the table manually.");
    }

    protected override string DefaultDatabaseSchema => "def";
    //https://dev.mysql.com/doc/refman/8.0/en/information-schema-general-table-reference.html
    protected override string? GetExternalTableSql(string database)
    {
        // MySQL has no external-table catalog equivalent in this driver.
        return null;
    }

    protected override string? GetProceduresSql(string database, string objectFilterName)
    {
        return MySqlCatalogSql.ProceduresSql(objectFilterName);
    }

    protected override List<(string databaseName, string defaultSchema)> GetDatabases()
    {
        var databases = new List<(string, string)>();
        using var con = GetConnection(Database);
        con.Open();

        using var cmd = con.CreateCommand();
        cmd.CommandText = MySqlCatalogSql.DatabasesSql;
        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
            databases.Add((rdr.GetString(0), DefaultDatabaseSchema));

        return databases;
    }

    protected override string GetSqlOfColumns(string dbName)
    {
        return MySqlCatalogSql.ColumnsSql;
    }

    protected override string GetSqlTablesAndOtherObjects(string dbName)
    {
        return MySqlCatalogSql.ObjectsSql;
    }

    protected override string? GetSynonymSql(string database)
    {
        // MySQL has no synonyms; the host hides the group.
        return null;
    }

}
