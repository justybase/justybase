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

    // Resolves the ALL_OBJECTS type of an object and asks DBMS_METADATA for
    // that type; falls back to the caller's type when the lookup finds nothing
    // (preserving the historical behavior for views/procedures).
    private string GetDispatchedDdl(string schema, string objectName, string fallbackDbmsType)
    {
        string? objectType = GetDbmsObjectType(schema, objectName);
        string dbmsType = objectType switch
        {
            "PACKAGE" => "PACKAGE",
            "PACKAGE BODY" => "PACKAGE_BODY",
            "FUNCTION" => "FUNCTION",
            "TRIGGER" => "TRIGGER",
            "MATERIALIZED VIEW" => "MATERIALIZED_VIEW",
            "VIEW" => "VIEW",
            "PROCEDURE" => "PROCEDURE",
            _ => fallbackDbmsType,
        };
        return GetDDLOracle(schema, objectName, dbmsType);
    }

    private string? GetDbmsObjectType(string schema, string objectName)
    {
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
                  AND OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW','PROCEDURE','FUNCTION','PACKAGE','PACKAGE BODY','TRIGGER','INDEX','SEQUENCE','SYNONYM','TYPE')
                ORDER BY OBJECT_TYPE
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
            return cmd.ExecuteScalar() as string;
        }
        catch (Exception)
        {
            return null;
        }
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
