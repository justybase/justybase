using System.Data;
using System.Data.Common;
using JustyBase.Helpers.Importers;
using JustyBase.ImportExport.Import;
using JustyBase.Oracle.Catalog;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.DriverIpc;
using JustyBase.PluginDatabaseBase.Models;

namespace OraclePlugin;

public sealed partial class Oracle : DatabaseService, IDatabaseConnectionConfigurator, IPostStatementProcessor, ICompileErrorSource
{
    private readonly OracleConnectionOptions? _oracleOptions;

    public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.Oracle;

    public Oracle(DbConnectionOptions options) : base(options)
    {
        _oracleOptions = options.OracleOptions;
        AutoCompletDatabaseMode = CurrentAutoCompletDatabaseMode.SchemaTable;
        preferDatabaseInCodes = false;
    }

    /// <summary>
    /// Builds an ODP.NET connection string from the saved login data plus the
    /// Oracle-specific options and opens it in the out-of-process
    /// justybase-driver-host-oracle sidecar (Settings → Database extensions).
    /// Address resolution order: connect-string override, legacy
    /// <c>Tns:</c>/<c>TLS:</c> host prefixes, SID mode (<c>host:port:SID</c>),
    /// then EZCONNECT <c>host:port/service</c>. TNS admin and wallet
    /// directories ride along as per-connection keywords, so settings never
    /// leak between concurrent connections.
    /// </summary>
    public override DbConnection GetConnection(string? databaseName, bool pooling = false)
        => RemoteDbConnection.Connect("oracle", BuildConnectionString(pooling));

    /// <summary>
    /// Builds the ODP.NET connection string for this configuration without
    /// resolving or spawning the driver host, so connection-string logic stays
    /// unit-testable in host-independent builds.
    /// </summary>
    internal string BuildConnectionString(bool pooling = false)
    {
        string database = Database;
        string server = (Ip ?? string.Empty).Trim();

        // Legacy "Tns:<directory>" host prefix: the directory applies to this
        // connection only.
        string? legacyTnsAdmin = server.StartsWith("Tns:", StringComparison.OrdinalIgnoreCase)
            ? CleanOption(server[4..])
            : null;
        string? tnsAdmin = CleanOption(_oracleOptions?.TnsAdminDirectory) ?? legacyTnsAdmin;
        string? wallet = CleanOption(_oracleOptions?.WalletDirectory) ?? tnsAdmin;

        static string Q(string value) =>
            value.Contains(';') || value.Contains('=') || value.Contains('"') || value.Trim() != value
                ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
                : value;

        string? connectOverride = CleanOption(_oracleOptions?.ConnectStringOverride);
        string dataSource;
        if (connectOverride is not null)
        {
            dataSource = connectOverride;
        }
        else if (legacyTnsAdmin is not null)
        {
            // Legacy form: database field holds the TNS alias.
            dataSource = database;
        }
        else if (server.StartsWith("TLS:", StringComparison.OrdinalIgnoreCase))
        {
            // Legacy form: "TLS:<data source>" (full EZCONNECT/descriptor, usually TCPS).
            dataSource = server[4..].Trim();
        }
        else if (server.Length == 0)
        {
            // No host: the database field is a TNS alias resolved through the
            // configured TNS_ADMIN directory (or a default one).
            dataSource = database;
        }
        else if (_oracleOptions?.UseSid == true)
        {
            dataSource = $"{HostPort(server)}:{database}";
        }
        else
        {
            dataSource = $"{HostPort(server)}/{database}";
        }

        var parts = new List<string>
        {
            $"User Id={Q(Username)}",
            $"Password={Q(Password)}",
            $"Data Source={Q(dataSource)}",
            $"Connection Timeout={CONNECTION_TIMEOUT}",
            $"Pooling={(pooling ? "true" : "false")}",
        };
        // ODP.NET 23.x rejects both "Wallet Location" and "WalletLocation" as
        // invalid attributes (ORA-50008); the wallet is picked up from the
        // TNS_ADMIN directory. A wallet-only configuration therefore folds
        // into TNS_ADMIN.
        var effectiveTnsAdmin = tnsAdmin ?? wallet;
        if (effectiveTnsAdmin is not null)
        {
            parts.Add($"TNS_ADMIN={Q(effectiveTnsAdmin)}");
        }

        string? role = CleanOption(_oracleOptions?.Role);
        if (role is not null && !string.Equals(role, "NORMAL", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add($"DBA Privilege={Q(role.ToUpperInvariant())}");
        }

        return string.Join(';', parts);
    }

    private string HostPort(string server)
    {
        // A colon in the host field means the user already typed host:port
        // (or an IPv6 literal); otherwise append the saved port.
        if (server.Contains(':'))
        {
            return server;
        }

        string port = (Port ?? string.Empty).Trim();
        return port.Length > 0 ? $"{server}:{port}" : server;
    }

    private static string? CleanOption(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public override IEnumerable<DatabaseObject> GetTablespaces(string database)
    {
        string resolvedDatabase = string.IsNullOrWhiteSpace(database) ? Database : database;
        try
        {
            return QueryTablespaces(resolvedDatabase,
                OracleCatalogSql.TablespacesSql,
                reader => $"{reader.GetString(1)} | {reader.GetString(2)}");
        }
        catch (DbException)
        {
            // DBA_TABLESPACES needs catalog privileges; fall back to the
            // distinct tablespaces holding objects visible to this user.
            try
            {
                return QueryTablespaces(resolvedDatabase,
                    OracleCatalogSql.UserTablespacesSql,
                    _ => "User tablespace");
            }
            catch (DbException)
            {
                return [];
            }
        }
    }

    private List<DatabaseObject> QueryTablespaces(
        string database,
        string sql,
        Func<DbDataReader, string> describe)
    {
        var tablespaces = new List<DatabaseObject>();
        using DbConnection con = GetConnection(database, pooling: false);
        con.Open();
        using DbCommand cmd = con.CreateCommand();
        cmd.CommandText = sql;
        using DbDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string name = reader.GetString(0);
            tablespaces.Add(new DatabaseObject(
                0,
                name,
                describe(reader),
                TypeInDatabaseEnum.Tablespace,
                "TABLESPACE",
                "ORACLE",
                null));
        }

        return tablespaces;
    }

    // NOTE: no InitialLONGFetchSize tuning anymore — setting it makes ODP.NET
    // throw under NativeAOT trimming in the sidecar. LONG column defaults are
    // fetched via SUBSTR in the shared catalog SQL (OracleCatalogSql) instead.

    public override async Task DbSpecificImportPart(IImportJob importJob, string randName, Action<string>? progress, bool tableExists = false)
    {
        try
        {
            using var conn = GetConnection(Connection.Database, pooling: false);
            conn.Open();
            await OracleImportHelper.OracleImportExecute(conn, importJob, randName, progress, tableExists);
            conn.Close();
        }
        catch (Exception ex)
        {
            progress?.Invoke($"[ERROR] {ex.Message}");
        }
    }

    protected override string GetSqlTablesAndOtherObjects(string dbName)
    {
        // Shared catalog (JustyBase.Oracle): one SQL serves this base (ordinals)
        // and the desktop host (named columns + appended loader extras).
        return OracleCatalogSql.ObjectsSql;
    }

    OracleVersionInfo _version = OracleVersionInfo.Unknown;

    protected override string GetLimitClause(object rowsCnt)
    {
        return $"FETCH FIRST {rowsCnt} ROWS ONLY";
    }

    protected override List<(string, string)> GetDatabases()
    {
        var databases = new List<(string, string)>();
        using var con = GetConnection(Database, pooling: false);
        con.Open();
        _version = OracleVersionInfo.Parse(con.ServerVersion);
        // ODP.NET's DbConnection.Database is empty over the driver host (the CDB
        // name came from OracleConnection.DatabaseName in-process); fall back to
        // the configured database/service name so the cache key stays stable.
        var databaseName = string.IsNullOrWhiteSpace(con.Database) ? Database : con.Database;
        databases.Add((databaseName, "SCHEMA"));
        con.Close();
        return databases;
    }

    protected override string GetSqlOfColumns(string dbName)
    {
        return OracleCatalogSql.ColumnsSqlFor(_version.SupportsDefaultOnNull);
    }

    //protected override string? getProcedureSql(string database, string schema, string procedureName)
    //{
    //    return 
    //        $"""
    //            SELECT TEXT FROM dba_source
    //            WHERE TYPE = 'PROCEDURE'
    //            AND OWNER = '{schema}'
    //            AND NAME = '{procedureName}'
    //        """;
    //}

    protected override string? GetProceduresSql(string database, string objectFilterName)
    {
        return OracleCatalogSql.ProceduresSql;
    }

    protected override string? GetViewsSql(string database, string objectFilterName)
    {
        return OracleCatalogSql.ViewsSql;
    }

    protected override string? GetExternalTableSql(string database)
    {
        // Oracle external tables are not exposed by this driver.
        return null;
    }

    protected override string? GetSynonymSql(string database)
    {
        return OracleCatalogSql.SynonymSql;
    }

    public override IEnumerable<DatabaseForeignKey> GetForeignKeys(string database, string schema, string? table)
    {
        var rows = new List<(string, string, string, string, string, string?, string?)>();
        using DbConnection con = GetConnection(database, pooling: false);
        con.Open();
        using DbCommand cmd = con.CreateCommand();
        cmd.CommandText = OracleCatalogSql.ForeignKeysSql(schema ?? string.Empty,
            string.IsNullOrWhiteSpace(table) ? null : table);
        using DbDataReader rdr = cmd.ExecuteReader();
        while (rdr.Read())
        {
            rows.Add((rdr.GetString(0), rdr.GetString(1), rdr.GetString(2), rdr.GetString(3), rdr.GetString(4), null, rdr.GetString(6)));
        }

        return BuildForeignKeys(rows);
    }

    public override string GetAddComment(string table, string database, string schema)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"COMMENT ON TABLE {tableCl} IS '<comment>';";
    }

    public override string GetExplainCode(string database, string schema, string table)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        string statementId = NewExplainStatementId();
        return
            $"""
            EXPLAIN PLAN SET STATEMENT_ID = '{statementId}' FOR SELECT * FROM {tableCl};
            SELECT PLAN_TABLE_OUTPUT FROM TABLE(DBMS_XPLAN.DISPLAY(NULL, '{statementId}', 'ALL'));
            """;
    }

    public override string GetGenerateStats(string database, string schema, string table)
    {
        return
            $"""
            BEGIN
                DBMS_STATS.GATHER_TABLE_STATS(
                    ownname => '{EscapeSqlLiteralValue(schema)}',
                    tabname => '{EscapeSqlLiteralValue(table)}',
                    cascade => TRUE);
            END;
            """;
    }

    public override string GetGroom(string database, string schema, string table)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        string schemaLiteral = EscapeSqlLiteralValue(schema);
        string tableLiteral = EscapeSqlLiteralValue(table);
        return
            $"""
            -- MOVE rebuilds the table segment; dependent indexes are left
            -- unusable until the rebuild below runs.
            ALTER TABLE {tableCl} MOVE;
            BEGIN
                FOR idx IN (
                    SELECT INDEX_NAME
                    FROM ALL_INDEXES
                    WHERE TABLE_OWNER = '{schemaLiteral}'
                      AND TABLE_NAME = '{tableLiteral}'
                ) LOOP
                    EXECUTE IMMEDIATE 'ALTER INDEX "' || REPLACE(idx.INDEX_NAME, '"', '""') || '" REBUILD';
                END LOOP;
            END;
            """;
    }

    public override string GetCreateSequencePatternText()
        => """
           CREATE SEQUENCE CUSTOMER_112 START WITH 1 INCREMENT BY 1 NOCACHE;
           -- Identity column alternative (12c+):
           --     id NUMBER GENERATED ALWAYS AS IDENTITY (START WITH 1 INCREMENT BY 1 NOCACHE)
           """;

    public override IDatabaseRowReader GetDatabaseRowReader(DbDataReader reader)
        => new OracleRowReader(reader);
}
