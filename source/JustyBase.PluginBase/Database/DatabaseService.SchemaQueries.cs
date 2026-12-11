using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Models;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;

namespace JustyBase.PluginDatabaseBase.Database;

public abstract partial class DatabaseService
{
    protected readonly Dictionary<string, Dictionary<string, Dictionary<string, DatabaseObject>>> _databaseSchemaTable = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> _databaseDefSchema = new(StringComparer.OrdinalIgnoreCase);

    //DatabaseSchemaTableColumn[database][schema][objectName][column]

    // Keep the legacy 32-bit map available to existing plugin subclasses.
    protected readonly Dictionary<string, Dictionary<int, ColumnInterval>> DatabaseTableIdColumnIntervalSpan = new(StringComparer.OrdinalIgnoreCase);

    protected readonly Dictionary<string, Dictionary<long, ColumnInterval>> DatabaseTableIdColumnIntervalSpan64 = new(StringComparer.OrdinalIgnoreCase);

    protected readonly Dictionary<string, DatabaseColumn[]> DatabaseColumnsList = new Dictionary<string, DatabaseColumn[]>(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> GetDatabases(string filter)
    {
        foreach (var item in _databaseSchemaTable.Keys)
        {
            if (DatabaseFilterHelper.MatchesPrefixOrUnderscore(item, filter))
            {
                yield return item;
            }
        }
    }
    public IEnumerable<string> GetSchemas(string database, string filter)
    {
        var resolvedDatabase = DatabaseSearchScopeHelper.ResolveDatabaseOrFirst(database, _databaseSchemaTable.Keys);
        if (resolvedDatabase is null)
        {
            yield break;
        }
        if (_databaseSchemaTable.TryGetValue(resolvedDatabase, out var pairs))
        {
            foreach (var item in pairs.Keys)
            {
                if (DatabaseFilterHelper.MatchesPrefixOrUnderscore(item, filter))
                {
                    yield return item;
                }
            }
        }
    }

    public IEnumerable<(DatabaseObject dbObject, string schema)> FindDbObject(string database, string schema, string name, bool cleanNames)
    {
        if (cleanNames)
        {
            database = CleanSqlWord(database, AutoCompletDatabaseMode);
            schema = CleanSqlWord(schema, AutoCompletDatabaseMode);
            name = CleanSqlWord(name, AutoCompletDatabaseMode);
        }

        var resolvedDatabase = DatabaseSearchScopeHelper.ResolveDatabaseOrFirst(database, _databaseSchemaTable.Keys);
        if (resolvedDatabase is not null && _databaseSchemaTable.TryGetValue(resolvedDatabase, out var pairs))
        {
            foreach (var item in pairs)
            {
                if ((string.IsNullOrEmpty(schema) || item.Key.Equals(schema, StringComparison.OrdinalIgnoreCase))
                    && name is not null && item.Value.TryGetValue(name, out var res))
                {
                    yield return (res, item.Key);
                }
            }
        }
    }

    private List<string> GetAvailableSchemas(string database, string? schema)
        => DatabaseSchemaResolver.GetAvailableSchemas(database, schema, _databaseDefSchema, _databaseSchemaTable);
    public IEnumerable<DatabaseObject> GetDbObjects(string database, string schema, string filter, TypeInDatabaseEnum typeInDatabase)
    {
        var resolvedDatabase = DatabaseSearchScopeHelper.ResolveDatabaseOrFirst(database, _databaseSchemaTable.Keys);
        if (resolvedDatabase is null)
        {
            yield break;
        }
        if (_databaseSchemaTable.TryGetValue(resolvedDatabase, out var pairs))
        {
            List<string> schemas = GetAvailableSchemas(resolvedDatabase, schema);
            foreach (var schemaX in schemas)
            {
                if (schemaX is not null && pairs.TryGetValue(schemaX, out var strings))
                {
                    foreach (var (_, item) in strings)
                    {
                        var itemName = item.Name;
                        if (DatabaseFilterHelper.MatchesPrefixOrUnderscore(itemName, filter))
                        {
                            if (typeInDatabase == TypeInDatabaseEnum.allObjects || item.TypeInDatabase == typeInDatabase)
                            {
                                yield return item;
                            }
                        }
                    }
                }
            }
        }
    }

    public virtual IEnumerable<DatabaseObject> GetTablespaces(string database)
    {
        _ = database;
        return [];
    }

    public virtual IEnumerable<DatabaseForeignKey> GetForeignKeys(string database, string schema, string? table)
    {
        _ = database;
        _ = schema;
        _ = table;
        return [];
    }

    /// <summary>
    /// Groups ordered (constraint, table, column, referenced table, referenced column,
    /// referenced database, referenced schema) rows into foreign keys, preserving
    /// first-seen constraint order.
    /// </summary>
    protected static List<DatabaseForeignKey> BuildForeignKeys(
        IEnumerable<(
            string Name,
            string Table,
            string Column,
            string ReferencedTable,
            string ReferencedColumn,
            string? ReferencedDatabase,
            string? ReferencedSchema)> rows)
    {
        var builders = new Dictionary<string, (
            string Name,
            string Table,
            string ReferencedTable,
            string? ReferencedDatabase,
            string? ReferencedSchema,
            List<string> Columns,
            List<string> ReferencedColumns)>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();

        foreach ((string name, string table, string column, string referencedTable, string referencedColumn,
            string? referencedDatabase, string? referencedSchema) in rows)
        {
            string key = table + "\u0000" + name;
            if (!builders.TryGetValue(key, out var builder))
            {
                builder = (name, table, referencedTable, referencedDatabase, referencedSchema, [], []);
                builders[key] = builder;
                order.Add(key);
            }

            builder.Columns.Add(column);
            builder.ReferencedColumns.Add(referencedColumn);
        }

        var result = new List<DatabaseForeignKey>(order.Count);
        foreach (string key in order)
        {
            var builder = builders[key];
            result.Add(new DatabaseForeignKey(
                builder.Name,
                builder.Table,
                builder.Columns,
                builder.ReferencedTable,
                builder.ReferencedColumns,
                builder.ReferencedDatabase,
                builder.ReferencedSchema));
        }

        return result;
    }

    public virtual IEnumerable<DatabaseColumn> GetColumns(string? database, string? schema, string? table, string filter)
    {
        if (table is null)
        {
            yield break;
        }
        var resolvedDatabase = DatabaseSearchScopeHelper.ResolveDatabaseOrFirst(database, _databaseSchemaTable.Keys);
        if (resolvedDatabase is null)
        {
            yield break;
        }

        List<string> schemas = GetAvailableSchemas(resolvedDatabase, schema);

        if (schemas.Count == 0)
        {
            yield break;
        }

        if (_databaseSchemaTable.TryGetValue(resolvedDatabase, out var schemaTableDict))
        {
            foreach (var schemaX in schemas)
            {
                if (schemaX is not null && schemaTableDict.TryGetValue(schemaX, out var tableDictionary))
                {
                    if (tableDictionary.TryGetValue(table, out var actualObject))
                    {
                        ColumnInterval? columnInterval = null;
                        if (DatabaseTableIdColumnIntervalSpan64.TryGetValue(resolvedDatabase, out var columnDictionary64)
                            && columnDictionary64.TryGetValue(actualObject.CatalogId, out var interval64))
                        {
                            columnInterval = interval64;
                        }
                        else if (actualObject.CatalogId is >= int.MinValue and <= int.MaxValue
                            && DatabaseTableIdColumnIntervalSpan.TryGetValue(resolvedDatabase, out var legacyColumnDictionary)
                            && legacyColumnDictionary.TryGetValue((int)actualObject.CatalogId, out var legacyInterval))
                        {
                            columnInterval = legacyInterval;
                        }

                        if (columnInterval is ColumnInterval foundInterval
                            && DatabaseColumnsList.TryGetValue(resolvedDatabase, out var columnsArray))
                        {
                            for (int i = foundInterval.FirstIndex; i < foundInterval.LastIndex && i < columnsArray.Length; i++)
                            {
                                var item = columnsArray[i];
                                if (DatabaseFilterHelper.MatchesContains(item.Name, filter))
                                {
                                    yield return columnsArray[i];
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    public IEnumerable<(DatabaseColumn, DatabaseObject)> GetColumnsFromAllTablesAndSchemas(string database, string schema)
    {
        foreach (var table in GetDbObjects(database, schema, "", TypeInDatabaseEnum.Table))
        {
            foreach (var item in GetColumns(database, schema, table.Name, ""))
            {
                yield return (item, table);
            }
        }
        foreach (var table in GetDbObjects(database, schema, "", TypeInDatabaseEnum.View))
        {
            foreach (var item in GetColumns(database, schema, table.Name, ""))
            {
                yield return (item, table);
            }
        }
    }

    protected Dictionary<string, Dictionary<string, Dictionary<string, ProcedureCachedInfo>>> _procedureDictCache = [];

    protected Dictionary<string, Dictionary<string, Dictionary<string, ViewCachedInfo>>> _viewDictCache = [];

    protected Dictionary<string, Dictionary<string, Dictionary<string, SynonymCachedInfo>>> _synonymTableDictCache = [];

    protected abstract string? GetProceduresSql(string database, string objectFilterName);

    protected virtual string? GetViewsSql(string database, string objectFilterName)
    {
        return "select table_schema,table_name, view_definition from information_schema.views";
    }

    protected abstract string? GetExternalTableSql(string database);

    protected abstract string? GetSynonymSql(string database);

    protected string? GetObjectCode(TypeInDatabaseEnum typeInDatabase, string database, string objectFilterName = "")
    {
        return typeInDatabase switch
        {
            TypeInDatabaseEnum.Procedure => GetProceduresSql(database, objectFilterName),
            TypeInDatabaseEnum.View => GetViewsSql(database, objectFilterName),
            TypeInDatabaseEnum.ExternalTable => GetExternalTableSql(database),
            TypeInDatabaseEnum.Synonym => GetSynonymSql(database),
            _ => null,
        };
    }

    protected (string, string, string) GetCleanedNames(string database, string schema, string tableName)
        => DatabaseSchemaResolver.GetCleanedNames(database, schema, tableName, QuoteNameIfNeeded);

    protected (string, string) GetCleanedNames(string schema, string tableName)
        => DatabaseSchemaResolver.GetCleanedNames(schema, tableName, QuoteNameIfNeeded);
    protected static string? CleanComment(string comment)
    {
        if (comment is null)
        {
            return null;
        }
        else
        {
            return EscapeSqlLiteral(comment);
        }
    }
    public virtual bool IsTypeInDatabaseSupported(TypeInDatabaseEnum typeInDatabase)
    {
        return typeInDatabase != TypeInDatabaseEnum.ExternalTable && typeInDatabase != TypeInDatabaseEnum.Synonym;
    }

    public async Task CacheAllObjects(TypeInDatabaseEnum[] typeInDatabaseArr, string databaseName = "", string procedureName = "")
    {
        await _cacheManager.CacheAllObjects(
            typeInDatabaseArr,
            databaseName,
            procedureName,
            getDatabases: GetDatabases,
            getConnection: GetConnection,
            configureConnection: ConfigureOpenConnection,
            createCommandFromConnection: CreateCommandFromConnection,
            getObjectCode: GetObjectCode,
            isTypeInDatabaseSupported: IsTypeInDatabaseSupported,
            netezza: this as INetezza,
            logger: Logger);
    }

    private string? GetProcedureSource(string database, string schema, string procedureName, int procedureId)
    {
        string? res = null;
        lock (_procedureDictCache)
        {
            if (database is not null && _procedureDictCache.TryGetValue(database, out var schemas)
                && schema is not null && schemas.TryGetValue(schema, out var procedures)
                && procedureName is not null && procedures.TryGetValue(procedureName, out var procedure)
                && (procedure.Id == procedureId || procedure.Id == -1))
            {
                res = procedure.ProcedureSource;
            }
        }
        return res;
    }

    public string? GetItemSource(TypeInDatabaseEnum typeInDatabase, string database, string schema, string itemNameOrSignature, int procedureId)
    {
        if (string.IsNullOrEmpty(database))
        {
            return null;
        }

        return typeInDatabase switch
        {
            TypeInDatabaseEnum.Procedure => GetProcedureSource(database, schema, itemNameOrSignature, procedureId),
            TypeInDatabaseEnum.View => GetViewSource(database, schema, itemNameOrSignature),
            TypeInDatabaseEnum.ExternalTable when this is INetezza netezza
                => netezza.GetExternalDataObject(database, schema, itemNameOrSignature),
            TypeInDatabaseEnum.Synonym => GetSynonymTarget(database, schema, itemNameOrSignature),
            _ => null,
        };
    }

    private string? GetSynonymTarget(string database, string schema, string itemNameOrSignature)
    {
        lock (_synonymTableDictCache)
        {
            if (_synonymTableDictCache.TryGetValue(database, out var schemas)
                && schema is not null && schemas.TryGetValue(schema, out var synonyms)
                && itemNameOrSignature is not null && synonyms.TryGetValue(itemNameOrSignature, out var synonym))
            {
                return synonym.RefObjNamePart3;
            }
        }

        return null;
    }

    public bool IsItemSourceContains(TypeInDatabaseEnum typeInDatabase, string database, string schema, string itemNameOrSignature, int procedureId, StringComparison comp, string searchWord, Regex? rx)
    {
        string? res = GetItemSource(typeInDatabase, database, schema, itemNameOrSignature, procedureId);
        if (string.IsNullOrEmpty(res))
        {
            return false;
        }

        if (rx is not null)
        {
            return rx.IsMatch(res);
        }

        return res.Contains(searchWord, comp);
    }

    public virtual async ValueTask<List<ProcedureCachedInfo>> GetProceduresSignaturesFromName(string database, string schema, string procName)
    {
        await Task.CompletedTask;
        return [new ProcedureCachedInfo() { ProcedureSignature = String.Empty }];
    }
    private string? GetViewSource(string database, string schema, string procedureName)
    {
        string? res = null;
        lock (_viewDictCache)
        {
            if (database is not null && _viewDictCache.TryGetValue(database, out var schemas)
                && schema is not null && schemas.TryGetValue(schema, out var procedures)
                && procedureName is not null && procedures.TryGetValue(procedureName, out var view))
            {
                res = view.ViewSource;
            }
        }
        return res;
    }

    protected abstract string GetSqlTablesAndOtherObjects(string dbName);
    protected abstract string GetSqlOfColumns(string dbName);

    protected virtual void LoadDatabaseObject(string database, DbConnection con)
    {
        using var cmd = CreateCommandFromConnection(con);
        cmd.CommandText = GetSqlTablesAndOtherObjects(database);
        using var rdr = cmd.ExecuteReader();
        var acualDb = _databaseSchemaTable[database];
        while (rdr.Read())
        {
            long catalogId = Convert.ToInt64(rdr.GetValue(0), CultureInfo.InvariantCulture);
            int objId = catalogId is >= int.MinValue and <= int.MaxValue ? (int)catalogId : 0;
            string objNme = rdr.GetString(1);
            string? desc = rdr.GetValue(2) as string;
            string schema = rdr.GetString(3);
            string databaseObjectType = rdr.GetString(4);
            string owner = rdr.GetString(5);
            DateTime? crtTime = rdr.GetValue(6) as DateTime?;
            string? parentObjectName = rdr.FieldCount > 7 && !rdr.IsDBNull(7) ? rdr.GetString(7) : null;
            // Optional trailing catalog status column (Oracle ALL_OBJECTS.STATUS
            // appended at index 8 by the Oracle driver, after the parent-name slot).
            string? status = rdr.FieldCount > 8 && !rdr.IsDBNull(8) ? rdr.GetString(8) : null;
            TypeInDatabaseEnum dbType = databaseObjectType.GetTypeInDatabaseEnumFromDbName();

            _ = acualDb.TryAdd(schema, []); // no StringComparer.OrdinalIgnoreCase by purpouse
            acualDb[schema][objNme] = new DatabaseObject(objId, objNme, desc, dbType, databaseObjectType, owner, crtTime)
            {
                CatalogId = catalogId,
                ParentObjectName = parentObjectName,
                Status = status,
            };
        }
    }

    protected virtual void LoadColumns(string database, DbConnection con)
    {
        var currentDic64 = new Dictionary<long, ColumnInterval>();

        using var cmd = CreateCommandFromConnection(con);

        cmd.CommandText = GetSqlOfColumns(database);
        using var rdr = cmd.ExecuteReader();

        List<DatabaseColumn> tempCols = [];
        int num = 0;
        long prevObjId = -1;
        int tmpA = 0;

        while (rdr.Read())
        {
            string columnName = rdr.GetString(1);
            long obejctId = Convert.ToInt64(rdr.GetValue(0), CultureInfo.InvariantCulture);

            string? desc = rdr.GetValue(2) as string;
            string columnTypeFullName = rdr.GetString(3);

            var notNull = rdr.GetValue(4);
            bool columnNotNull = false;
            if (notNull is bool boolNotNull) // false/true
            {
                columnNotNull = boolNotNull;
            }
            else if (notNull is int intNotNull) // 0/1
            {
                columnNotNull = intNotNull > 0;
            }
            else if (notNull is long longNotNull) // SQLite returns Int64 for 0/1
            {
                columnNotNull = longNotNull > 0;
            }
            else if (notNull is decimal decimalNotNull) // Oracle NUMBER(1) flags arrive as Decimal
            {
                columnNotNull = decimalNotNull > 0;
            }

            if (prevObjId != -1 && prevObjId != obejctId)
            {
                currentDic64[prevObjId] = new ColumnInterval() { FirstIndex = tmpA, LastIndex = num };
                tmpA = num;
            }
            prevObjId = obejctId;
            // LONG defaults (Oracle DATA_DEFAULT) may surface as a provider
            // string type rather than System.String; fall back to text form.
            string? colDefValue = rdr.GetValue(5) switch
            {
                null => null,
                DBNull => null,
                string text => text,
                object value => Convert.ToString(value, CultureInfo.InvariantCulture),
            };

            tempCols.Add(new DatabaseColumn(columnName, desc, columnTypeFullName, columnNotNull, colDefValue));
            num++;
        }
        if (prevObjId != -1)
        {
            currentDic64[prevObjId] = new ColumnInterval() { FirstIndex = tmpA, LastIndex = num };
        }
        var currentDic32 = new Dictionary<int, ColumnInterval>();
        foreach (var (catalogId, interval) in currentDic64)
        {
            if (catalogId is >= int.MinValue and <= int.MaxValue)
            {
                currentDic32[(int)catalogId] = interval;
            }
        }
        lock (_lock2)
        {
            DatabaseTableIdColumnIntervalSpan64[database] = currentDic64;
            DatabaseTableIdColumnIntervalSpan[database] = currentDic32;
            DatabaseColumnsList[database] = tempCols.ToArray();
        }
    }
    protected virtual string DefaultDatabaseSchema => "SCHEMA";

    protected virtual List<(string databaseName, string defaultSchema)> GetDatabases()
    {
        using var con = GetConnection(Database);
        con.Open();
        return [(con.Database, DefaultDatabaseSchema)];
    }

}
