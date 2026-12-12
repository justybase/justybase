using JustyBase.Db2.Catalog;
using JustyBase.Db2.Ddl;
using JustyBase.Db2.Schema;
using JustyBase.ImportExport.Import;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
// Namespace exported by the JustyBase.Db2.IBMCompat package.
using IBM.Data.Db2;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DB2Plugin;

public sealed class DB2DatabaseService : DatabaseService
{
    public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.DB2;

    private readonly Db2ConnectionOptions? _db2Options;

    public DB2DatabaseService(DbConnectionOptions options) : base(options)
    {
        _db2Options = options.Db2Options;
        AutoCompletDatabaseMode = CurrentAutoCompletDatabaseMode.SchemaTable;
        preferDatabaseInCodes = false;
    }

    public override DbConnection GetConnection(string? databaseName, bool pooling = true)
    {
        databaseName ??= Database;

        DB2ConnectionStringBuilder builder = new DB2ConnectionStringBuilder();
        builder.UserID = Username;
        builder.Password = Password;

        builder.Server = Ip;
        // The managed JustyBase.Db2 driver parses "host:port" from Server (ParseServer).
        // An explicit Port is appended unless Ip already carries one
        // ("host:port", bracketed IPv6) — mirroring the MySql plugin pattern.
        if (!string.IsNullOrWhiteSpace(Ip) && !string.IsNullOrWhiteSpace(Port) && !Ip.Contains(':'))
        {
            builder.Server = $"{Ip.Trim()}:{Port.Trim()}";
        }
        builder.Database = databaseName;
        builder.Connect_Timeout = CONNECTION_TIMEOUT;
        builder.Pooling = pooling;

        if (_db2Options is { } db2Options)
        {
            if (!string.IsNullOrWhiteSpace(db2Options.CurrentSchema))
            {
                builder["CurrentSchema"] = db2Options.CurrentSchema.Trim();
            }

            if (db2Options.UseSsl)
            {
                builder.UseSSL = true;
            }

            if (db2Options.StatementTimeoutSeconds is int timeout && timeout > 0)
            {
                builder["StatementTimeout"] = timeout;
            }
        }

        //Connection = new DB2Connection(builder.ConnectionString);
        var conn = new DB2Connection(builder.ConnectionString);
        conn.InfoMessage += DB2Connection_InfoMessage;

        return conn;
    }

    private void DB2Connection_InfoMessage(object sender, DB2InfoMessageEventArgs e)
    {
        List<string> arr = [];
        for (int i = 0; i < e.Errors.Count; i++)
        {
            arr.Add(e.Errors[i].Message);
        }
        DbMessageAction?.Invoke(string.Join(Environment.NewLine, arr));
    }

    private readonly Dictionary<string, IReadOnlyList<DatabaseObject>> _tablespacesCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Db2 tablespaces are database-level objects, not schema children. The
    /// schema tree shows them under a dedicated "Tablespaces" node so they do
    /// not create a phantom empty schema.
    /// </summary>
    public override IEnumerable<DatabaseObject> GetTablespaces(string database)
    {
        string resolvedDatabase = string.IsNullOrWhiteSpace(database) ? Database : database;
        lock (_tablespacesCache)
        {
            if (_tablespacesCache.TryGetValue(resolvedDatabase, out var cached))
            {
                return cached;
            }
        }

        List<DatabaseObject> tablespaces = [];
        try
        {
            using var con = GetConnection(resolvedDatabase);
            con.Open();
            using var cmd = CreateCommandFromConnection(con);
            cmd.CommandText = Db2CatalogSql.TablespacesSql;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string name = reader.GetString(0);
                int id = Convert.ToInt32(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                string owner = reader.GetString(2);
                string type = reader.GetString(3);
                int pageSize = Convert.ToInt32(reader.GetValue(4), System.Globalization.CultureInfo.InvariantCulture);
                string remarks = reader.GetString(5);
                string management = type switch
                {
                    "D" => "Database managed (DMS)",
                    "S" => "System managed (SMS)",
                    _ => $"Unknown management ({type})",
                };
                string description = $"ID {id} | Owner {owner} | {management} | Page size {pageSize} bytes";
                if (!string.IsNullOrWhiteSpace(remarks))
                {
                    description += $" | {remarks}";
                }

                tablespaces.Add(new DatabaseObject(
                    id,
                    name,
                    description,
                    TypeInDatabaseEnum.Tablespace,
                    "TABLESPACE",
                    owner,
                    null));
            }
        }
        catch (Exception ex)
        {
            Logger.TrackError(ex, isCrash: false);
        }

        lock (_tablespacesCache)
        {
            _tablespacesCache[resolvedDatabase] = tablespaces;
        }

        return tablespaces;
    }

    public override void ClearCachedData()
    {
        base.ClearCachedData();
        lock (_tablespacesCache)
        {
            _tablespacesCache.Clear();
        }
    }

    protected override string GetSqlTablesAndOtherObjects(string dbName)
    {
        // Shared catalog (JustyBase.Db2): one SQL serves this base (ordinals)
        // and the desktop host (named columns + appended loader extras).
        return Db2CatalogSql.ObjectsSql;
    }

    private readonly Dictionary<int, (string PROVIDER_TYPE_NAME, string CREATE_PARAMS, string SQL_TYPE_NAME)> dataTypes = new();

    protected override List<(string, string)> GetDatabases()
    {
        var databases = new List<(string, string)>();
        using (var con = GetConnection(Database))
        {
            con.Open();
            if (dataTypes.Count == 0)
            {
                var dt = con.GetSchema("DataTypes");

                for (int i = 0; i < dt.Rows.Count; i++)
                {
                    var currentRow = dt.Rows[i];
                    var providerIdObj = currentRow["PROVIDER_TYPE"];
                    string? typeName = currentRow["PROVIDER_TYPE_NAME"]?.ToString();
                    string? createParams = currentRow["CREATE_PARAMS"]?.ToString();
                    string? sqlTypeName = currentRow["SQL_TYPE_NAME"]?.ToString();
                    if (providerIdObj is int providerId && typeName is string && sqlTypeName is not null && createParams is not null)
                    {
                        dataTypes[providerId] = (typeName, createParams, sqlTypeName);
                    }
                }
            }

            databases.Add((con.Database, "SCHEMA"));
        }
        return databases;
    }

    protected override string GetSqlOfColumns(string dbName)
    {
        return Db2CatalogSql.ColumnsSql;
    }

    protected override string? GetProceduresSql(string database, string objectFilterName)
    {
        return Db2CatalogSql.ProceduresSql(objectFilterName);
    }

    protected override string? GetViewsSql(string database, string objectFilterName)
    {
        return Db2CatalogSql.ViewsSql;
    }

    public override bool IsTypeInDatabaseSupported(TypeInDatabaseEnum typeInDatabase)
    {
        return typeInDatabase != TypeInDatabaseEnum.ExternalTable;
    }

    protected override string? GetSynonymSql(string database)
    {
        return Db2CatalogSql.SynonymSql;
    }

    public override async ValueTask<List<ProcedureCachedInfo>> GetProceduresSignaturesFromName(string database, string schema, string procName)
    {
        List<ProcedureCachedInfo> ll = [];
        if (!_procedureDictCache.ContainsKey(database))
        {
            await CacheAllObjects([TypeInDatabaseEnum.Procedure], database);
        }

        if (_procedureDictCache.TryGetValue(database, out var d1) && d1.TryGetValue(schema, out var d2) &&
            d2.TryGetValue(procName, out var d3))
        {
            ll.Add(d3);
        }

        return ll;
    }

    public override async ValueTask GetCreateViewTextStringBuilder(StringBuilder sb, string database, string schema, string tableName)
    {
        if (!_viewDictCache.ContainsKey(database))
        {
            await CacheAllObjects(new TypeInDatabaseEnum[] { TypeInDatabaseEnum.View }, database);
        }
        if (_viewDictCache.TryGetValue(database, out var d1)
            && d1.TryGetValue(schema, out var d2)
            && d2.TryGetValue(tableName, out var d3)
            )
        {
            sb.Append(d3.ViewSource);
            return;
        }
        sb.Append("no view text avaiable");
    }

    public override async ValueTask GetCreateSynonymTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string synonymName)
    {
        // Db2 aliases are not returned by SYSCAT.NICKNAMES; resolve them from the
        // BASE_* columns first (shared loader), then fall back to the nickname cache.
        try
        {
            using var con = GetConnection(database);
            con.Open();
            var target = await Db2SchemaLoader.LoadAliasTargetAsync(con, schema, synonymName).ConfigureAwait(false);
            if (target is not null)
            {
                var alias = GetQuotedTwoOrTreePartName(null, schema, synonymName, force: true);
                var referenced = GetQuotedTwoOrTreePartName(null, target.Schema, target.Name, force: true);
                stringBuilder.Append(target.IsSequence
                    ? $"CREATE ALIAS {alias} FOR SEQUENCE {referenced};" + Environment.NewLine
                    : $"CREATE ALIAS {alias} FOR TABLE {referenced};" + Environment.NewLine);
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.TrackError(ex, isCrash: false);
        }

        if (!_synonymTableDictCache.ContainsKey(database))
        {
            await CacheAllObjects([TypeInDatabaseEnum.Synonym], database);
        }

        if (_synonymTableDictCache.TryGetValue(database, out var d1) && d1.TryGetValue(schema, out var d2) &&
            d2.TryGetValue(synonymName, out var d3))
        {
            var f = GetQuotedTwoOrTreePartName(database, schema, synonymName);
            var g = GetQuotedTwoOrTreePartName(d3.RefObjNamePart1, d3.RefObjNamePart2, d3.RefObjNamePart3, force: true);
            stringBuilder.Append($"CREATE NICKNAME {f} FOR {g};");
            return;
        }
        stringBuilder.Append($"PROBLEM ! {database}.{schema}.{synonymName}");
    }

    public override async ValueTask GetCreateProcedureTextStringBuilder(StringBuilder sb, string database, string schema, string procName, bool forceFreshCode = false)
    {
        //var (cleanSchema, cleanTableName) = GetCleanedNames(schema, procName);

        List<ProcedureCachedInfo> list = await GetProceduresSignaturesFromName(database, schema, procName);
        if (list.Count == 0)
        {
            sb.Append(" NO SOURCE FOUND");
            return;
        }

        sb.Append(list[0].ProcedureSource);
    }


    public override async ValueTask GetCreateTableTextStringBuilder(StringBuilder sb, string database, string schema, string tableName, string? overrideTableName = null, string? middleCode = null, string? endingCode = null, List<string>? distOverride = null)
    {
        // DDL parts (storage, distribution, PK/FK/checks, indexes, triggers, partitions)
        // load through the shared JustyBase.Db2 loader; rendering lives in the generator.
        using var conn = GetConnection(database);
        conn.Open();
        var parts = await Db2SchemaLoader.LoadTableDdlPartsAsync(conn, schema, tableName, database).ConfigureAwait(false);
        sb.Append(Db2DdlGenerator.CreateTable(parts, overrideTableName, middleCode, endingCode));
    }

    /// <summary>Db2 LUW paginates with FETCH FIRST; LIMIT is rejected (-104).</summary>
    protected override string GetLimitClause(object rowsCnt) => $"FETCH FIRST {rowsCnt} ROWS ONLY";

    /// <summary>Db2 renames with RENAME TABLE; ALTER TABLE ... RENAME TO is rejected (-104).</summary>
    public override string GetTableRenameCode(string fullName) => $"RENAME TABLE {fullName} TO NEW_NAME;";

    /// <summary>Db2 does not accept the SQLite-style DROP ... IF EXISTS spelling.</summary>
    public override string GetDropIndex(string database, string schema, string index)
        => $"DROP INDEX {GetQuotedTwoOrTreePartName(null, schema, index, force: true)};";

    public override string GetDropTrigger(string database, string schema, string trigger)
        => $"DROP TRIGGER {GetQuotedTwoOrTreePartName(null, schema, trigger, force: true)};";

    /// <summary>Db2 CTAS requires WITH DATA instead of Netezza's DISTRIBUTE ON RANDOM.</summary>
    public override string GetCreateFromCode(string fullName)
        => $"CREATE TABLE ABC AS (SELECT T1.* FROM {fullName} AS T1) WITH DATA;";

    public override string GetAddComment(string table, string database, string schema)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"COMMENT ON TABLE {tableCl} IS '<comment>';";
    }

    /// <summary>Db2 LUW explains a statement with EXPLAIN PLAN FOR.</summary>
    public override string GetExplainCode(string database, string schema, string table)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"EXPLAIN PLAN FOR SELECT * FROM {tableCl};";
    }

    public override async ValueTask GetCreateIndexTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string indexName)
    {
        using var conn = GetConnection(database);
        conn.Open();
        var index = await Db2SchemaLoader.LoadIndexDdlAsync(conn, schema, indexName).ConfigureAwait(false);
        if (index is null)
        {
            stringBuilder.AppendLine(CultureInfo.InvariantCulture, $"-- Index {schema}.{indexName} was not found.");
            return;
        }

        stringBuilder.AppendLine(Db2DdlGenerator.CreateIndex(index));
    }

    public override async ValueTask GetCreateTriggerTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string triggerName)
    {
        using var conn = GetConnection(database);
        conn.Open();
        var text = await Db2SchemaLoader.LoadTriggerTextAsync(conn, schema, triggerName).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
        {
            stringBuilder.AppendLine(CultureInfo.InvariantCulture, $"-- Trigger {schema}.{triggerName} was not found.");
            return;
        }

        string trimmed = text.Trim();
        stringBuilder.AppendLine(trimmed);
        if (!trimmed.EndsWith(';'))
        {
            stringBuilder.AppendLine(";");
        }
    }

    public override async ValueTask GetCreatePartitionTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string partitionName)
    {
        using var conn = GetConnection(database);
        conn.Open();
        var partition = await Db2SchemaLoader.LoadPartitionAsync(conn, schema, partitionName).ConfigureAwait(false);
        if (partition is null)
        {
            stringBuilder.AppendLine(CultureInfo.InvariantCulture, $"-- Partition {partitionName} was not found.");
            return;
        }

        var dot = partitionName.LastIndexOf('.');
        string tableName = dot > 0 ? partitionName[..dot] : partitionName;
        stringBuilder.Append(Db2DdlGenerator.CreatePartitionComment(schema, tableName, partition));
    }

    public override string GetCreateSynonymPatternText()
        => "CREATE ALIAS <schema>.<alias> FOR TABLE <schema>.<table>;";

    public override string GetCreateProcedureCall(string database, string schema, string tableName)
    {
        // Procedure objects are keyed as "NAME - PARAM_COUNT" so overloads stay
        // distinct in the tree; Db2 CALL itself takes "schema.name(args)".
        string name = tableName;
        string arguments = string.Empty;

        int paren = name.IndexOf('(');
        if (paren >= 0)
        {
            arguments = name[paren..];
            name = name[..paren];
        }
        else
        {
            int suffix = name.LastIndexOf(" - ", StringComparison.Ordinal);
            if (suffix > 0)
            {
                string countText = name[(suffix + 3)..].Trim();
                name = name[..suffix].Trim();
                if (int.TryParse(countText, out int count) && count > 0)
                {
                    arguments = "(" + string.Join(", ", Enumerable.Range(1, count).Select(i => $"<ARG{i}>")) + ")";
                }
            }
        }

        string qualified = GetQuotedTwoOrTreePartName(database, schema, name);
        return $"CALL {qualified}{arguments};";
    }

    /// <summary>Db2 maintenance equivalent of Netezza GROOM.</summary>
    public override string GetGroom(string database, string schema, string table)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"REORG TABLE {tableCl};";
    }

    /// <summary>Db2 maintenance equivalent of Netezza GENERATE STATISTICS.</summary>
    public override string GetGenerateStats(string database, string schema, string table)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"RUNSTATS ON TABLE {tableCl} WITH DISTRIBUTION AND DETAILED INDEXES ALL;";
    }

    public override async ValueTask GetReCreateTableTextStringBuilder(StringBuilder sb, string database, string schema, string tableName)
    {
        var ddl = new StringBuilder();
        await GetCreateTableTextStringBuilder(ddl, database, schema, tableName);

        string qualified = GetQuotedTwoOrTreePartName(database, schema, tableName);
        string backupName = BuildBackupTableName(tableName);
        string backupQualified = GetQuotedTwoOrTreePartName(database, schema, backupName);

        sb.AppendLine($"-- Recreate {qualified} in place. Review dependencies, privileges and the backup name before running.");
        sb.AppendLine("-- 1. Keep the current table as a backup (Db2 requires an unqualified rename target).");
        sb.AppendLine($"RENAME TABLE {qualified} TO {QuoteNameIfNeeded(backupName)};");
        sb.AppendLine();
        sb.AppendLine("-- 2. Create the replacement table.");
        sb.Append(ddl);
        sb.AppendLine();
        sb.AppendLine("-- 3. Copy the data.");
        sb.AppendLine($"INSERT INTO {qualified} SELECT * FROM {backupQualified};");
        sb.AppendLine();
        sb.AppendLine("-- 4. Refresh statistics.");
        sb.AppendLine($"RUNSTATS ON TABLE {qualified} WITH DISTRIBUTION AND DETAILED INDEXES ALL;");
        sb.AppendLine();
        sb.AppendLine($"-- 5. Drop {backupQualified} only after verifying the rebuilt table and its dependants.");
    }

    private static string BuildBackupTableName(string tableName)
    {
        string prefix = tableName.Length > 110 ? tableName[..110] : tableName;
        return $"{prefix}_BAK_{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
    }

    public override async Task DbSpecificImportPart(IImportJob importJob, string randName, Action<string>? progress, bool tableExists = false)
    {
        await Task.Run(() =>
        {
            using var conn = GetConnection(null) as DB2Connection;
            if (conn is null)
            {
                return;
            }

            conn.Open();
            if (!tableExists)
            {
                string[] headers = importJob.ReturnHeadersWithDataTypes(DatabaseKind.Db2);
                string SQL = $"CREATE TABLE {randName} ({string.Join(',', headers)}){Environment.NewLine}ORGANIZE BY ROW{Environment.NewLine}COMPRESS YES{Environment.NewLine};";
                using DbCommand cmd = conn.CreateCommand();
                cmd.CommandText = SQL;
                cmd.ExecuteNonQuery();
            }

            using DB2BulkCopy cpy = new DB2BulkCopy(conn, DB2BulkCopyOptions.TableLock);
            cpy.BulkCopyTimeout = DEFAULT_COMMAND_TIMEOUT;
            cpy.DestinationTableName = randName;
            cpy.NotifyAfter = 10_000;
            cpy.DB2RowsCopied += (o, e) => progress?.Invoke($"Copied {e.RowsCopied:N0}");
            cpy.WriteToServer(importJob.AsReader);

            if (cpy.Errors.Count > 0)
            {
                if (progress is not null)
                {
                    progress?.Invoke($"{cpy.Errors.Count} Errors");
                    foreach (DB2Error item in cpy.Errors)
                    {
                        progress?.Invoke($"ERROR! Row: {item.RowNumber} Message:{item.Message}");
                    }
                    cpy.Close();
                    conn.Close();
                }
                else
                {
                    throw new Exception($"{cpy.Errors.Count} Errors");
                }
            }
            else
            {
                cpy.Close();
                conn.Close();
            }
        });
    }

    public override string GetEmpty(string table, string database, string schema)
    {
        var tableCl = GetQuotedTwoOrTreePartName(database, schema, table);

        return @$"TRUNCATE TABLE {tableCl} IMMEDIATE;";
    }

    protected override string? GetExternalTableSql(string database)
    {
        // Db2 external tables are not implemented; the host hides the group.
        return null;
    }
}
