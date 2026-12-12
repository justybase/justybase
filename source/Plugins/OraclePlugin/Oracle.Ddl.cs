using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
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
        var txt = await Task.Run(() => GetDDLOracle(schema, tableName, "TABLE"));
        sb.Append(txt);
    }

    public override async ValueTask GetCreateViewTextStringBuilder(StringBuilder sb, string database, string schema, string viewName)
    {
        var txt = await Task.Run(() => GetDispatchedDdl(schema, viewName, "VIEW"));

        sb.Append(
            $"""
            {txt}
            --SELECT * FROM ALL_VIEWS WHERE OWNER = '{EscapeSqlLiteralValue(schema)}' AND VIEW_NAME = '{EscapeSqlLiteralValue(viewName)}'
            """);
    }

    public override async ValueTask GetCreateProcedureTextStringBuilder(StringBuilder sb, string database, string schema, string procName, bool forceFreshCode = false)
    {
        var txt = await Task.Run(() => GetDispatchedDdl(schema, procName, "PROCEDURE"));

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
        var txt = await Task.Run(() => GetDDLOracle(schema, indexName, "INDEX"));
        stringBuilder.Append(txt);
    }

    public override async ValueTask GetCreateTriggerTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string triggerName)
    {
        var txt = await Task.Run(() => GetDDLOracle(schema, triggerName, "TRIGGER"));
        stringBuilder.Append(txt);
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

        string ddl = await Task.Run(() => GetDDLOracle(schema, synonymName, "SYNONYM"));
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

    // Resolves every ALL_OBJECTS type that shares the object name and asks
    // DBMS_METADATA for each scriptable one (package/type specs before their
    // bodies); falls back to the caller's type when the lookup finds nothing
    // (preserving the historical behavior for views/procedures).
    private string GetDispatchedDdl(string schema, string objectName, string fallbackDbmsType)
    {
        List<string> objectTypes = GetDbmsObjectTypes(schema, objectName);
        if (objectTypes.Count == 0)
        {
            return GetDDLOracle(schema, objectName, fallbackDbmsType);
        }

        // Oracle stores a package (or object type) as two ALL_OBJECTS rows with
        // the same name: the spec and its body. GET_DDL('PACKAGE') returns only
        // the spec, so emit both parts in declaration order.
        var parts = new List<string>(objectTypes.Count);
        foreach (string objectType in objectTypes)
        {
            string? dbmsType = objectType switch
            {
                "PACKAGE" => "PACKAGE",
                "PACKAGE BODY" => "PACKAGE_BODY",
                "TYPE" => "TYPE",
                "TYPE BODY" => "TYPE_BODY",
                "FUNCTION" => "FUNCTION",
                "TRIGGER" => "TRIGGER",
                "MATERIALIZED VIEW" => "MATERIALIZED_VIEW",
                "VIEW" => "VIEW",
                "PROCEDURE" => "PROCEDURE",
                _ => null,
            };
            if (dbmsType is not null)
            {
                parts.Add(GetDDLOracle(schema, objectName, dbmsType));
            }
        }

        return parts.Count == 0
            ? GetDDLOracle(schema, objectName, fallbackDbmsType)
            : string.Join("\n\n", parts);
    }

    private List<string> GetDbmsObjectTypes(string schema, string objectName)
    {
        var objectTypes = new List<string>();
        try
        {
            using DbConnection conn = GetConnection(Database, false);
            conn.Open();
            using DbCommand cmd = conn.CreateCommand();
            if (cmd is OracleCommand oracleCommand)
            {
                oracleCommand.BindByName = true;
            }

            cmd.CommandText =
                """
                SELECT OBJECT_TYPE
                FROM ALL_OBJECTS
                WHERE UPPER(OWNER) = UPPER(:owner)
                  AND UPPER(OBJECT_NAME) = UPPER(:name)
                  AND OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW','PROCEDURE','FUNCTION','PACKAGE','PACKAGE BODY','TYPE','TYPE BODY','TRIGGER','INDEX','SEQUENCE','SYNONYM')
                ORDER BY CASE OBJECT_TYPE
                    WHEN 'PACKAGE' THEN 0
                    WHEN 'PACKAGE BODY' THEN 1
                    WHEN 'TYPE' THEN 2
                    WHEN 'TYPE BODY' THEN 3
                    ELSE 4
                END, OBJECT_TYPE
                """;
            DbParameter ownerParameter = cmd.CreateParameter();
            ownerParameter.ParameterName = "owner";
            ownerParameter.DbType = DbType.String;
            ownerParameter.Value = schema;
            cmd.Parameters.Add(ownerParameter);

            DbParameter nameParameter = cmd.CreateParameter();
            nameParameter.ParameterName = "name";
            nameParameter.DbType = DbType.String;
            nameParameter.Value = objectName;
            cmd.Parameters.Add(nameParameter);
            using DbDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                objectTypes.Add(reader.GetString(0));
            }
        }
        catch (Exception)
        {
            objectTypes.Clear();
        }

        return objectTypes;
    }

    private static string EscapeSqlLiteralValue(string value)
        => value.Replace("'", "''", StringComparison.Ordinal);

    private static string ReadDdlScalar(object? value) => value switch
    {
        null => "",
        string text => text,
        OracleClob clob => clob.Value,
        _ => value.ToString() ?? "",
    };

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
        var txt = await Task.Run(() => BuildPartitionScript(schema, partitionName));
        stringBuilder.Append(txt);
    }

    // Builds an ALTER TABLE ... ADD PARTITION script from live partition
    // metadata. partitionName follows the host convention "TABLE.PARTITION"
    // when available; a bare partition name is resolved by lookup.
    private string BuildPartitionScript(string schema, string partitionName)
    {
        string tableFilter = string.Empty;
        string partitionFilter = partitionName;
        int dot = partitionName.IndexOf('.');
        if (dot > 0)
        {
            tableFilter = partitionName[..dot].Trim('"');
            partitionFilter = partitionName[(dot + 1)..].Trim('"');
        }

        try
        {
            using DbConnection conn = GetConnection(Database, pooling: false);
            conn.Open();

            using (DbCommand cmd = conn.CreateCommand())
            {
                if (cmd is OracleCommand oracleCommand)
                {
                    oracleCommand.BindByName = true;
                }

                cmd.CommandText = """
                    SELECT TABLE_NAME, PARTITION_NAME, HIGH_VALUE, TABLESPACE_NAME
                    FROM ALL_TAB_PARTITIONS
                    WHERE UPPER(TABLE_OWNER) = UPPER(:p_owner)
                      AND (:p_table IS NULL OR UPPER(TABLE_NAME) = UPPER(:p_table))
                      AND UPPER(PARTITION_NAME) = UPPER(:p_part)
                    """;
                AddBind(cmd, "p_owner", schema);
                AddBind(cmd, "p_table", tableFilter);
                AddBind(cmd, "p_part", partitionFilter);
                using DbDataReader reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    string table = reader.GetString(0);
                    string partition = reader.GetString(1);
                    string highValue = reader.IsDBNull(2) ? "MAXVALUE" : reader.GetString(2);
                    string tablespace = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                    string partitioningType = GetPartitioningType(conn, schema, table);
                    string qualified = GetQuotedTwoOrTreePartName(null, schema, table, force: true);
                    string tablespaceSuffix = string.IsNullOrWhiteSpace(tablespace)
                        ? string.Empty
                        : $" TABLESPACE {QuoteNameIfNeeded(tablespace)}";
                    string valuesClause = partitioningType switch
                    {
                        "LIST" => $"VALUES ({highValue})",
                        "HASH" => string.Empty,
                        _ => $"VALUES LESS THAN ({highValue})",
                    };
                    return
                        $"-- Partition {partition} of {qualified} ({partitioningType} partitioning; existing bound: {highValue}).\n" +
                        $"ALTER TABLE {qualified} ADD PARTITION {QuoteNameIfNeeded(partition)} {valuesClause}{tablespaceSuffix};\n";
                }
            }

            using (DbCommand cmd = conn.CreateCommand())
            {
                if (cmd is OracleCommand oracleCommand)
                {
                    oracleCommand.BindByName = true;
                }

                cmd.CommandText = """
                    SELECT TABLE_NAME, PARTITION_NAME, SUBPARTITION_NAME, HIGH_VALUE, TABLESPACE_NAME
                    FROM ALL_TAB_SUBPARTITIONS
                    WHERE UPPER(TABLE_OWNER) = UPPER(:p_owner)
                      AND (:p_table IS NULL OR UPPER(TABLE_NAME) = UPPER(:p_table))
                      AND UPPER(SUBPARTITION_NAME) = UPPER(:p_part)
                    """;
                AddBind(cmd, "p_owner", schema);
                AddBind(cmd, "p_table", tableFilter);
                AddBind(cmd, "p_part", partitionFilter);
                using DbDataReader reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    string table = reader.GetString(0);
                    string partition = reader.GetString(1);
                    string subpartition = reader.GetString(2);
                    string highValue = reader.IsDBNull(3) ? "MAXVALUE" : reader.GetString(3);
                    string tablespace = reader.IsDBNull(4) ? string.Empty : reader.GetString(4);
                    string qualified = GetQuotedTwoOrTreePartName(null, schema, table, force: true);
                    string tablespaceSuffix = string.IsNullOrWhiteSpace(tablespace)
                        ? string.Empty
                        : $" TABLESPACE {QuoteNameIfNeeded(tablespace)}";
                    string subpartitioningType = GetPartitioningType(conn, schema, table, subpartition: true);
                    string valuesClause = subpartitioningType switch
                    {
                        "LIST" => $" VALUES ({highValue})",
                        "HASH" => string.Empty,
                        _ => $" VALUES LESS THAN ({highValue})",
                    };
                    return
                        $"-- Subpartition {subpartition} of {qualified}.{partition} ({subpartitioningType} subpartitioning; existing bound: {highValue}).\n" +
                        $"ALTER TABLE {qualified} MODIFY PARTITION {QuoteNameIfNeeded(partition)} ADD SUBPARTITION {QuoteNameIfNeeded(subpartition)}{valuesClause}{tablespaceSuffix};\n";
                }
            }

            return $"-- Partition {partitionName} was not found in schema {schema}.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private string GetPartitioningType(DbConnection conn, string schema, string table, bool subpartition = false)
    {
        try
        {
            using DbCommand cmd = conn.CreateCommand();
            if (cmd is OracleCommand oracleCommand)
            {
                oracleCommand.BindByName = true;
            }

            // Column name is chosen from two constants, never user input.
            string column = subpartition ? "SUBPARTITIONING_TYPE" : "PARTITIONING_TYPE";
            cmd.CommandText = $"""
                SELECT {column} FROM ALL_PART_TABLES
                WHERE UPPER(OWNER) = UPPER(:p_owner) AND UPPER(TABLE_NAME) = UPPER(:p_table)
                """;
            AddBind(cmd, "p_owner", schema);
            AddBind(cmd, "p_table", table);
            string? type = cmd.ExecuteScalar() as string;
            return string.IsNullOrWhiteSpace(type) ? "RANGE" : type;
        }
        catch (DbException)
        {
            return "RANGE";
        }
    }

    private static void AddBind(DbCommand cmd, string name, string? value)
    {
        DbParameter parameter = cmd.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.String;
        parameter.Value = string.IsNullOrEmpty(value) ? DBNull.Value : value;
        cmd.Parameters.Add(parameter);
    }

    private string GetDDLOracle(string schema, string objectName, string type)
    {
        string sql = $"SELECT DBMS_METADATA.GET_DDL('{EscapeSqlLiteralValue(type)}', '{EscapeSqlLiteralValue(objectName)}', '{EscapeSqlLiteralValue(schema)}') FROM DUAL";
        try
        {
            using DbConnection conn = GetConnection(Database, false);
            conn.Open();

            // Pretty, semicolon-terminated output for the editor tab. These are
            // session transform parameters; DDL connections are not pooled, so
            // the settings cannot leak into other work.
            using (DbCommand transform = conn.CreateCommand())
            {
                transform.CommandText =
                    """
                    BEGIN
                        DBMS_METADATA.SET_TRANSFORM_PARAM(DBMS_METADATA.SESSION_TRANSFORM, 'PRETTY', TRUE);
                        DBMS_METADATA.SET_TRANSFORM_PARAM(DBMS_METADATA.SESSION_TRANSFORM, 'SQLTERMINATOR', TRUE);
                    END;
                    """;
                transform.ExecuteNonQuery();
            }

            using DbCommand cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return ReadDdlScalar(cmd.ExecuteScalar());
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
