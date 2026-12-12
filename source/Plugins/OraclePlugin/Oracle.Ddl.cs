using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using JustyBase.Oracle.Ddl;
using JustyBase.Oracle.Schema;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginDatabaseBase.Models;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace OraclePlugin;

// DDL generation for the Oracle driver, built on DBMS_METADATA.GET_DDL.
// Object-type strings follow DBMS_METADATA conventions: multi-word types use
// underscores ('PACKAGE_BODY', 'MATERIALIZED_VIEW'), everything else is the
// ALL_OBJECTS.OBJECT_TYPE spelling.
public partial class Oracle
{
    public override async ValueTask GetCreateTableTextStringBuilder(StringBuilder sb, string database, string schema, string tableName, string? overrideTableName = null, string? middleCode = null, string? endingCode = null, List<string>? distOverride = null)
    {
        var txt = await GetDdlOrErrorAsync(async () =>
        {
            using var conn = GetConnection(Database, pooling: false);
            conn.Open();
            return await OracleSchemaLoader.LoadDdlAsync(conn, schema, overrideTableName ?? tableName, "TABLE").ConfigureAwait(false);
        });
        sb.Append(txt);
    }

    public override async ValueTask GetCreateViewTextStringBuilder(StringBuilder sb, string database, string schema, string viewName)
    {
        var txt = await GetDdlOrErrorAsync(async () =>
        {
            using var conn = GetConnection(Database, pooling: false);
            conn.Open();
            return await OracleSchemaLoader.LoadDispatchedDdlAsync(conn, schema, viewName, "VIEW").ConfigureAwait(false);
        });

        sb.Append(
            $"""
            {txt}
            --SELECT * FROM ALL_VIEWS WHERE OWNER = '{EscapeSqlLiteralValue(schema)}' AND VIEW_NAME = '{EscapeSqlLiteralValue(viewName)}'
            """);
    }

    public override async ValueTask GetCreateProcedureTextStringBuilder(StringBuilder sb, string database, string schema, string procName, bool forceFreshCode = false)
    {
        var txt = await GetDdlOrErrorAsync(async () =>
        {
            using var conn = GetConnection(Database, pooling: false);
            conn.Open();
            return await OracleSchemaLoader.LoadDispatchedDdlAsync(conn, schema, procName, "PROCEDURE").ConfigureAwait(false);
        });

        sb.Append(
            $"""
            {txt}
            --SELECT TEXT, LINE FROM ALL_SOURCE
            --WHERE OWNER = '{EscapeSqlLiteralValue(schema)}' AND NAME = '{EscapeSqlLiteralValue(procName)}'
            --ORDER BY LINE
            """);
    }

    public override async ValueTask GetCreateIndexTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string indexName)
    {
        var txt = await GetDdlOrErrorAsync(async () =>
        {
            using var conn = GetConnection(Database, pooling: false);
            conn.Open();
            return await OracleSchemaLoader.LoadDdlAsync(conn, schema, indexName, "INDEX").ConfigureAwait(false);
        });
        stringBuilder.Append(txt);
    }

    public override async ValueTask GetCreateTriggerTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string triggerName)
    {
        var txt = await GetDdlOrErrorAsync(async () =>
        {
            using var conn = GetConnection(Database, pooling: false);
            conn.Open();
            return await OracleSchemaLoader.LoadDdlAsync(conn, schema, triggerName, "TRIGGER").ConfigureAwait(false);
        });
        stringBuilder.Append(txt);
    }

    // Preserves the historical DBMS_METADATA error-as-text behavior: a failed
    // DDL load surfaces its exception message as the script text.
    private static async Task<string> GetDdlOrErrorAsync(Func<Task<string?>> load)
    {
        try
        {
            return await load().ConfigureAwait(false) ?? string.Empty;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public override async ValueTask GetCreateSynonymTextStringBuilder(
        StringBuilder stringBuilder,
        string database,
        string schema,
        string synonymName)
    {
        if (!_synonymTableDictCache.ContainsKey(database))
        {
            await CacheAllObjects([TypeInDatabaseEnum.Synonym], database);
        }

        if (_synonymTableDictCache.TryGetValue(database, out var schemas)
            && schemas.TryGetValue(schema, out var synonyms)
            && synonyms.TryGetValue(synonymName, out SynonymCachedInfo? info))
        {
            string synonym = GetQuotedTwoOrTreePartName(database, schema, synonymName);
            string target = GetQuotedTwoOrTreePartName(
                null, info.RefObjNamePart1, info.RefObjNamePart3, force: true);

            if (!string.IsNullOrWhiteSpace(info.RefObjNamePart2)
                && !string.Equals(info.RefObjNamePart2, "PROBLEM", StringComparison.Ordinal))
            {
                target += "@" + info.RefObjNamePart2;
            }

            stringBuilder.Append(CultureInfo.InvariantCulture, $"CREATE SYNONYM {synonym} FOR {target};");
            return;
        }

        string ddl = await GetDdlOrErrorAsync(async () =>
        {
            using var conn = GetConnection(Database, pooling: false);
            conn.Open();
            return await OracleSchemaLoader.LoadDdlAsync(conn, schema, synonymName, "SYNONYM").ConfigureAwait(false);
        });
        stringBuilder.Append(
            ddl.Contains("CREATE", StringComparison.OrdinalIgnoreCase)
                ? ddl
                : $"PROBLEM ! {database}.{schema}.{synonymName}\n{ddl}");
    }

    public override string GetCreateFromCode(string fullName)
        => $"CREATE TABLE ABC AS SELECT * FROM {fullName};";

    public override string GetCreateProcedureCall(string database, string schema, string tableName)
    {
        var ext = "";
        if (tableName.EndsWith(')'))
        {
            int index = tableName.LastIndexOf('(');
            ext = tableName[index..];
            tableName = tableName[..tableName.IndexOf('(')];
        }

        var f = GetQuotedTwoOrTreePartName(database, schema, tableName);
        return $"BEGIN {f}{ext}; END;";
    }

    public override async ValueTask GetReCreateTableTextStringBuilder(StringBuilder sb, string database, string schema, string tableName)
    {
        var ddl = new StringBuilder();
        await GetCreateTableTextStringBuilder(ddl, database, schema, tableName);

        string qualified = GetQuotedTwoOrTreePartName(database, schema, tableName);
        string backupName = BuildBackupTableName(tableName);
        string backupQualified = GetQuotedTwoOrTreePartName(database, schema, backupName);

        sb.AppendLine($"-- Recreate {qualified} in place. Review dependencies, privileges and the backup name before running.");
        sb.AppendLine("-- 1. Keep the current table as a backup so the rebuild can be rolled back by rename.");
        sb.AppendLine($"ALTER TABLE {qualified} RENAME TO {QuoteNameIfNeeded(backupName)};");
        sb.AppendLine();
        sb.AppendLine("-- 2. Create the replacement table.");
        sb.Append(ddl);
        sb.AppendLine();
        sb.AppendLine("-- 3. Copy the data.");
        sb.AppendLine($"INSERT INTO {qualified} SELECT * FROM {backupQualified};");
        sb.AppendLine();
        sb.AppendLine($"-- 4. Drop {backupQualified} only after verifying the rebuilt table and its dependants.");
    }

    private static string BuildBackupTableName(string tableName)
    {
        string prefix = tableName.Length > 110 ? tableName[..110] : tableName;
        return $"{prefix}_BAK_{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
    }

    private static string EscapeSqlLiteralValue(string value)
        => value.Replace("'", "''", StringComparison.Ordinal);

    public override string GetRefreshMaterializedViewText(string database, string schema, string materializedViewName)
    {
        string qualified = GetQuotedTwoOrTreePartName(null, schema, materializedViewName);
        return $"BEGIN DBMS_MVIEW.REFRESH('{EscapeSqlLiteralValue(qualified)}'); END;";
    }

    public override string GetCreateIndexPatternText(string database, string schema, string tableName)
    {
        var tableCl = GetQuotedTwoOrTreePartName(database, schema, tableName);
        string indexName = QuoteNameIfNeeded($"IX_{tableName}_COL");
        return
            $"""
            CREATE INDEX {indexName} ON {tableCl} (<column>)
                TABLESPACE <tablespace>;

            -- Unique:            CREATE UNIQUE INDEX {indexName} ON {tableCl} (<column>);
            -- Function-based:    CREATE INDEX {indexName} ON {tableCl} (UPPER(<column>));
            -- Bitmap:            CREATE BITMAP INDEX {indexName} ON {tableCl} (<column>);
            -- Invisible:         CREATE INDEX {indexName} ON {tableCl} (<column>) INVISIBLE;
            -- Partitioned local: CREATE INDEX {indexName} ON {tableCl} (<column>) LOCAL;
            """;
    }

    public override string GetCreatePartitionPatternText(string database, string schema, string tableName)
    {
        var tableCl = GetQuotedTwoOrTreePartName(database, schema, tableName);
        return
            $"""
            CREATE TABLE {tableCl} (
                <columns>
            )
            PARTITION BY RANGE (<partition_key>)
            (
                PARTITION <p_before> VALUES LESS THAN (<bound_before>),
                PARTITION <p_after> VALUES LESS THAN (MAXVALUE)
            );

            -- LIST alternative:
            -- PARTITION BY LIST (<key>) (PARTITION <p1> VALUES ('A', 'B'), PARTITION <p_other> VALUES (DEFAULT))
            -- HASH alternative (no VALUES clause on ADD PARTITION):
            -- PARTITION BY HASH (<key>) PARTITIONS 8
            -- Add a partition to an existing range/list table:
            -- ALTER TABLE {tableCl} ADD PARTITION <name> VALUES LESS THAN (<bound>) TABLESPACE <tablespace>;
            """;
    }

    public override string GetCreateProcedurePatternText()
        => """
           CREATE OR REPLACE PACKAGE <schema>.<package_name> AS
               FUNCTION <function_name>(<params>) RETURN <type>;
               PROCEDURE <procedure_name>(<params>);
           END <package_name>;
           /
           CREATE OR REPLACE PACKAGE BODY <schema>.<package_name> AS
               FUNCTION <function_name>(<params>) RETURN <type> IS
               BEGIN
                   RETURN <value>;
               END <function_name>;

               PROCEDURE <procedure_name>(<params>) IS
               BEGIN
                   NULL;
               END <procedure_name>;
           END <package_name>;
           /

           -- Standalone procedure:
           -- CREATE OR REPLACE PROCEDURE <schema>.<procedure_name>(<params>) AS
           -- BEGIN
           --     NULL;
           -- END;
           """;

    public override async ValueTask GetCreatePartitionTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string partitionName)
    {
        try
        {
            using var conn = GetConnection(Database, pooling: false);
            conn.Open();
            var partition = await OracleSchemaLoader.LoadPartitionAsync(conn, schema, partitionName).ConfigureAwait(false);
            stringBuilder.Append(partition is null
                ? $"-- Partition {partitionName} was not found in schema {schema}."
                : OracleDdlGenerator.CreatePartitionScript(partition));
        }
        catch (Exception ex)
        {
            stringBuilder.Append(ex.Message);
        }
    }
}
