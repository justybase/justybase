using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using MySql.Data.MySqlClient;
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

        var cb = new MySqlConnectionStringBuilder
        {
            Database = databaseName
        };
        int index = Ip.IndexOf(':');
        if (index != -1)
        {
            cb.Server = Ip[..index];
            cb.Port = uint.Parse(Ip[(index + 1)..]);
        }
        else
        {
            cb.Server = Ip;
            cb.Port = uint.Parse(Port);
        }

        cb.UserID = Username;
        cb.Password = Password;
        if (!string.IsNullOrWhiteSpace(SslMode))
        {
            MySqlSslMode? mapped = SslMode.Trim().ToLowerInvariant() switch
            {
                "disable" => MySqlSslMode.Disabled,
                "prefer" => MySqlSslMode.Preferred,
                "require" => MySqlSslMode.Required,
                "verifyca" => MySqlSslMode.VerifyCA,
                "verifyfull" => MySqlSslMode.VerifyFull,
                _ => null,
            };
            if (mapped is { } sslMode)
            {
                cb.SslMode = sslMode;
            }
        }

        Connection = new MySqlConnection(cb.ConnectionString);

        return Connection;
    }

    public override IEnumerable<DatabaseForeignKey> GetForeignKeys(string database, string schema, string? table)
    {
        var rows = new List<(string Name, string Table, string Column, string ReferencedTable, string ReferencedColumn, string? ReferencedDatabase, string? ReferencedSchema)>();
        using var con = GetConnection(database);
        con.Open();

        using var cmd = con.CreateCommand();
        string tableFilter = string.IsNullOrWhiteSpace(table)
            ? string.Empty
            : $"AND kcu.table_name = '{EscapeSqlLiteral(table)}'";
        cmd.CommandText =
            $"""
            SELECT kcu.constraint_name, kcu.table_name, kcu.column_name,
                   kcu.referenced_table_name, kcu.referenced_column_name,
                   kcu.referenced_table_schema
            FROM information_schema.KEY_COLUMN_USAGE kcu
            JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
              ON rc.constraint_name = kcu.constraint_name
             AND rc.constraint_schema = kcu.constraint_schema
            WHERE kcu.constraint_schema = '{EscapeSqlLiteral(schema ?? string.Empty)}'
              AND kcu.referenced_table_name IS NOT NULL
              {tableFilter}
            ORDER BY kcu.table_name, kcu.constraint_name, kcu.ordinal_position;
            """;

        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
        {
            // MySQL schemas are databases; the referenced schema is the referenced database.
            rows.Add((rdr.GetString(0), rdr.GetString(1), rdr.GetString(2), rdr.GetString(3), rdr.GetString(4),
                null, rdr.GetValue(5) as string));
        }

        return BuildForeignKeys(rows);
    }

    public override ValueTask GetCreateTableTextStringBuilder(StringBuilder sb, string database, string schema, string tableName, string? overrideTableName = null, string? middleCode = null, string? endingCode = null, List<string>? distOverride = null)
    {
        // P4: implement SHOW CREATE TABLE. Until then the host hides DDL
        // actions, but a direct call must not crash the caller.
        sb.Append("-- MySQL DDL for ").Append(tableName)
            .AppendLine(" is not implemented yet; create the table manually.");
        return ValueTask.CompletedTask;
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
        // The procedures catalog is not implemented yet; the host hides the group.
        return null;
    }

    protected override string GetSqlOfColumns(string dbName)
    {
        return """
            SELECT 
                RF.REF_ID
                , C.COLUMN_NAME
                , C.COLUMN_COMMENT
                , C.COLUMN_TYPE
                , CASE WHEN C.IS_NULLABLE = 'NO' THEN 1 ELSE 0 END AS IS_NOT_NULL
                , C.COLUMN_DEFAULT
            FROM INFORMATION_SCHEMA.COLUMNS C
            JOIN
            (
                SELECT 
                    DENSE_RANK() OVER (ORDER BY I.TABLE_CATALOG, I.TABLE_SCHEMA, I.TABLE_NAME) AS REF_ID
                    , I.TABLE_NAME
                    , I.TABLE_COMMENT
                    , I.TABLE_SCHEMA
                    , I.TABLE_TYPE
                    , '' AS OWNER
                    , I.CREATE_TIME AS CREATEDATATIME
                    , I.TABLE_CATALOG
                FROM INFORMATION_SCHEMA.TABLES I
            ) RF ON RF.TABLE_CATALOG = C.TABLE_CATALOG AND RF.TABLE_NAME = C.TABLE_NAME 
                AND RF.TABLE_CATALOG = C.TABLE_CATALOG
            ORDER BY C.TABLE_CATALOG,C.TABLE_SCHEMA,C.TABLE_NAME
            """;
    }

    protected override string GetSqlTablesAndOtherObjects(string dbName)
    {
        return
            """
            SELECT 
                DENSE_RANK() OVER (ORDER BY I.TABLE_CATALOG, I.TABLE_SCHEMA, I.TABLE_NAME) AS REF_ID
                , I.TABLE_NAME
                , I.TABLE_COMMENT
                , I.TABLE_SCHEMA
                , I.TABLE_TYPE
                , '' AS OWNER
                , I.CREATE_TIME AS CREATEDATATIME
                , I.TABLE_CATALOG
            FROM INFORMATION_SCHEMA.TABLES I
            """;
    }

    protected override string? GetSynonymSql(string database)
    {
        // MySQL has no synonyms; the host hides the group.
        return null;
    }

}
