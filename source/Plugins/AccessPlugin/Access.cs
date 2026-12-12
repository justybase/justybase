using JustyBase.Access.Ddl;
using JustyBase.Access.Models;
using JustyBase.Access.Schema;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using System.Data.Common;
using System.Text;
using UCanAccess;
using UCanAccess.AccessCrypto;

namespace AccessPlugin;

/// <summary>
/// Microsoft Access database service backed by the pure .NET UCanAccess provider.
/// </summary>
public sealed class Access : DatabaseService, ILoginDataAwareDatabaseService
{
    public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.Access;

    private readonly Dictionary<string, Dictionary<string, Dictionary<string, DatabaseColumn[]>>> _columns =
        new(StringComparer.OrdinalIgnoreCase);

    private AccessSchemaSnapshot? _snapshot;
    private string? _snapshotDatabase;

    public AccessConnectionOptions ConnectionOptions { get; private set; } = new();

    public Access(DbConnectionOptions options)
        : base(options)
    {
        AutoCompletDatabaseMode = CurrentAutoCompletDatabaseMode.SchemaTable
            | CurrentAutoCompletDatabaseMode.SchemaOptional
            | CurrentAutoCompletDatabaseMode.DatabaseAndSchemaOptional;
        preferDatabaseInCodes = false;
        PrefrerUpperCase = false;
    }

    public void ApplyLoginData(LoginDataModel loginData)
    {
        ArgumentNullException.ThrowIfNull(loginData);
        ConnectionOptions = loginData.AccessOptions ?? new AccessConnectionOptions();
    }

    public override DbConnection GetConnection(string? databaseName, bool pooling = true)
    {
        string path = ResolveDatabasePath(databaseName);
        string connectionString = BuildConnectionString(path);
        var connection = new UCanAccessConnection(connectionString)
        {
            // The optional crypto package is part of this plugin so plaintext and
            // modern encrypted ACCDB files follow the same provider path.
            DatabaseOpener = new AccessCryptoOpener()
        };
        Connection = connection;
        return connection;
    }

    protected override List<(string databaseName, string defaultSchema)> GetDatabases()
    {
        string path = ResolveDatabasePath(null);
        return [(path, DefaultDatabaseSchema)];
    }

    protected override string DefaultDatabaseSchema => "MAIN";

    protected override string GetSqlTablesAndOtherObjects(string dbName) => string.Empty;

    protected override string GetSqlOfColumns(string dbName) => string.Empty;

    protected override string? GetProceduresSql(string database, string objectFilterName) => null;

    protected override string? GetViewsSql(string database, string objectFilterName)
        => "SELECT NULL AS SCHEMA_, NULL AS VIEW_NAME, NULL AS VIEW_SOURCE WHERE 1 = 0";

    protected override string? GetExternalTableSql(string database) => null;

    protected override string? GetSynonymSql(string database) => null;

    protected override void LoadDatabaseObject(string database, DbConnection con)
    {
        Dictionary<string, Dictionary<string, DatabaseObject>> databaseObjects =
            _databaseSchemaTable[database];
        Dictionary<string, DatabaseObject> mainObjects = [];
        databaseObjects[DefaultDatabaseSchema] = mainObjects;

        var snapshot = GetSnapshot(database, con);
        int id = 1;
        foreach (var table in snapshot.Tables)
        {
            TypeInDatabaseEnum objectType = table.IsView ? TypeInDatabaseEnum.View : TypeInDatabaseEnum.Table;
            mainObjects[table.Name] = new DatabaseObject(
                id++,
                table.Name,
                null,
                objectType,
                table.IsView ? "VIEW" : "TABLE",
                "ACCESS",
                null);
        }
    }

    protected override void LoadColumns(string database, DbConnection con)
    {
        var databaseColumns = new Dictionary<string, Dictionary<string, DatabaseColumn[]>>(
            StringComparer.OrdinalIgnoreCase)
        {
            [DefaultDatabaseSchema] = new Dictionary<string, DatabaseColumn[]>(StringComparer.OrdinalIgnoreCase)
        };

        var snapshot = GetSnapshot(database, con);
        foreach (var table in snapshot.Tables)
        {
            if (table.Columns is null)
            {
                continue;
            }

            databaseColumns[DefaultDatabaseSchema][table.Name] = table.Columns
                .Select(column => new DatabaseColumn(
                    column.Name,
                    null,
                    string.IsNullOrWhiteSpace(column.DataType) ? "TEXT" : column.DataType,
                    !column.Nullable,
                    column.DefaultValue)
                {
                    IsPrimaryKey = column.IsPrimaryKey,
                })
                .ToArray();
        }

        _columns[database] = databaseColumns;
    }

    private AccessSchemaSnapshot GetSnapshot(string database, DbConnection con)
    {
        if (_snapshot is not null &&
            string.Equals(_snapshotDatabase, database, StringComparison.OrdinalIgnoreCase))
        {
            return _snapshot;
        }

        _snapshot = AccessSchemaLoader.LoadCatalog(con, database);
        _snapshotDatabase = database;
        return _snapshot;
    }

    public override IEnumerable<DatabaseColumn> GetColumns(string? database, string? schema, string? table, string filter)
    {
        if (string.IsNullOrWhiteSpace(database)
            || string.IsNullOrWhiteSpace(schema)
            || string.IsNullOrWhiteSpace(table)
            || !_columns.TryGetValue(database, out var databases)
            || !databases.TryGetValue(schema, out var schemas)
            || !schemas.TryGetValue(table, out var columns))
        {
            yield break;
        }

        foreach (DatabaseColumn column in columns)
        {
            if (string.IsNullOrWhiteSpace(filter)
                || column.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                yield return column;
            }
        }
    }

    public override bool IsTypeInDatabaseSupported(TypeInDatabaseEnum typeInDatabase)
        => typeInDatabase is TypeInDatabaseEnum.Table or TypeInDatabaseEnum.View;

    public override void ClearCachedData()
    {
        base.ClearCachedData();
        _columns.Clear();
        _snapshot = null;
        _snapshotDatabase = null;
    }

    public override string QuoteNameIfNeeded(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        if (word.Length >= 2 && word[0] == '[' && word[^1] == ']')
        {
            return word;
        }

        return $"[{word.Replace("]", "]]", StringComparison.Ordinal)}]";
    }

    public override string GetTableDropCode(string fullName) => $"DROP TABLE {fullName};";

    public override string GetTableRenameCode(string fullName) => $"ALTER TABLE {fullName} RENAME TO [ABC];";

    public override string GetShortSelectCode(string fullName) => $"SELECT TOP 100 * FROM {fullName};";

    public override string GetEmpty(string table, string database, string schema)
    {
        // Access/Jet has no TRUNCATE; DELETE FROM is the supported reset.
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"DELETE FROM {tableCl};";
    }

    public override string GetCreateFromCode(string fullName)
        => $"SELECT TOP 100 * INTO [ABC] FROM {fullName};";

    public override string GetTop100Select(
        string database,
        string schema,
        string table,
        bool snippetMode,
        bool addWhereToTextCols = false)
    {
        // Access exposes user tables without a database/schema qualifier. The
        // synthetic MAIN schema used by the schema tree is an IDE grouping only.
        string tableName = QuoteNameIfNeeded(table);
        return $"SELECT TOP 100 * FROM {tableName};";
    }

    public override ValueTask GetCreateTableTextStringBuilder(
        StringBuilder sb,
        string database,
        string schema,
        string tableName,
        string? overrideTableName = null,
        string? middleCode = null,
        string? endingCode = null,
        List<string>? distOverride = null)
    {
        DatabaseColumn[] columns = GetColumns(database, schema, tableName, "").ToArray();
        var model = new AccessSchemaTable(
            overrideTableName ?? tableName,
            database,
            AccessObjectKind.Table,
            Columns: columns.Select(column => new AccessSchemaColumn(
                column.Name,
                string.IsNullOrWhiteSpace(column.FullTypeName) ? "TEXT" : column.FullTypeName,
                Nullable: !column.ColumnNotNull,
                IsPrimaryKey: column.IsPrimaryKey,
                DefaultValue: column.COLDEFAULT)).ToList());
        sb.Append(AccessDdlGenerator.CreateTable(model));
        return ValueTask.CompletedTask;
    }

    private string ResolveDatabasePath(string? databaseName)
    {
        string path = string.IsNullOrWhiteSpace(databaseName) ? Database : databaseName;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("An Access database file path is required.");
        }

        string fullPath = Path.GetFullPath(path);
        string extension = Path.GetExtension(fullPath);
        if (!extension.Equals(".mdb", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".accdb", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Access connections require an .mdb or .accdb file.", nameof(databaseName));
        }

        return fullPath;
    }

    private string BuildConnectionString(string path)
    {
        var values = new List<string>
        {
            $"Data Source={QuoteConnectionValue(path)}",
            $"Read Only={ConnectionOptions.ReadOnly.ToString().ToLowerInvariant()}",
            $"Show Schema={ConnectionOptions.ShowSchema.ToString().ToLowerInvariant()}",
            $"Allow External Links={ConnectionOptions.AllowExternalLinks.ToString().ToLowerInvariant()}",
            $"Lazy Load={ConnectionOptions.LazyLoad.ToString().ToLowerInvariant()}",
            $"Keep Mirror=true",
            $"Mirror Mode={QuoteConnectionValue(string.IsNullOrWhiteSpace(ConnectionOptions.MirrorMode) ? "memory" : ConnectionOptions.MirrorMode)}"
        };

        if (!string.IsNullOrEmpty(Password))
        {
            values.Add($"Password={QuoteConnectionValue(Password)}");
        }

        return string.Join(';', values);
    }

    private static string QuoteConnectionValue(string value)
        => $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
