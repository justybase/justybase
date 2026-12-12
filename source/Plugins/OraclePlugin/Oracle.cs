using System.Data;
using System.Data.Common;
using JustyBase.Helpers.Importers;
using JustyBase.ImportExport.Import;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.PluginDatabaseBase.Models;
using Oracle.ManagedDataAccess.Client;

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
    /// Builds an ODP.NET connection from the saved login data plus the
    /// Oracle-specific options. Address resolution order: connect-string
    /// override, legacy <c>Tns:</c>/<c>TLS:</c> host prefixes, SID mode
    /// (<c>host:port:SID</c>), then EZCONNECT <c>host:port/service</c>.
    /// TNS admin and wallet directories are applied as builder properties on
    /// this connection only — the process-global
    /// <c>OracleConfiguration</c> is never mutated, so concurrent connections
    /// with different directories cannot leak settings into each other.
    /// </summary>
    public override DbConnection GetConnection(string? databaseName, bool pooling = false)
    {
        string database = Database;
        string server = (Ip ?? string.Empty).Trim();

        // Legacy "Tns:<directory>" host prefix: the directory applies to this
        // connection only (previously it mutated global OracleConfiguration).
        string? legacyTnsAdmin = server.StartsWith("Tns:", StringComparison.OrdinalIgnoreCase)
            ? CleanOption(server[4..])
            : null;
        string? tnsAdmin = CleanOption(_oracleOptions?.TnsAdminDirectory) ?? legacyTnsAdmin;
        string? wallet = CleanOption(_oracleOptions?.WalletDirectory) ?? tnsAdmin;

        var builder = new OracleConnectionStringBuilder
        {
            UserID = Username,
            Password = Password,
            ConnectionTimeout = CONNECTION_TIMEOUT,
            Pooling = pooling,
        };
        if (tnsAdmin is not null)
        {
            builder.TnsAdmin = tnsAdmin;
        }

        if (wallet is not null)
        {
            builder.WalletLocation = wallet;
        }

        string? role = CleanOption(_oracleOptions?.Role);
        if (role is not null && !string.Equals(role, "NORMAL", StringComparison.OrdinalIgnoreCase))
        {
            builder.DBAPrivilege = role.ToUpperInvariant();
        }

        string? connectOverride = CleanOption(_oracleOptions?.ConnectStringOverride);
        if (connectOverride is not null)
        {
            builder.DataSource = connectOverride;
        }
        else if (legacyTnsAdmin is not null)
        {
            // Legacy form: database field holds the TNS alias.
            builder.DataSource = database;
        }
        else if (server.StartsWith("TLS:", StringComparison.OrdinalIgnoreCase))
        {
            // Legacy form: "TLS:<data source>" (full EZCONNECT/descriptor, usually TCPS).
            builder.DataSource = server[4..].Trim();
        }
        else if (server.Length == 0)
        {
            // No host: the database field is a TNS alias resolved through the
            // configured TNS_ADMIN directory (or a default one).
            builder.DataSource = database;
        }
        else if (_oracleOptions?.UseSid == true)
        {
            builder.DataSource = $"{HostPort(server)}:{database}";
        }
        else
        {
            builder.DataSource = $"{HostPort(server)}/{database}";
        }

        return new OracleConnection(builder.ConnectionString);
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
                """
                SELECT TABLESPACE_NAME, CONTENTS, STATUS
                FROM DBA_TABLESPACES
                ORDER BY TABLESPACE_NAME
                """,
                reader => $"{reader.GetString(1)} | {reader.GetString(2)}");
        }
        catch (DbException)
        {
            // DBA_TABLESPACES needs catalog privileges; fall back to the
            // distinct tablespaces holding objects visible to this user.
            try
            {
                return QueryTablespaces(resolvedDatabase,
                    """
                    SELECT TABLESPACE_NAME, 'USER', 'ONLINE'
                    FROM (
                        SELECT TABLESPACE_NAME FROM ALL_TABLES
                        UNION
                        SELECT TABLESPACE_NAME FROM ALL_INDEXES
                    )
                    WHERE TABLESPACE_NAME IS NOT NULL
                    ORDER BY TABLESPACE_NAME
                    """,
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

    public override DbCommand CreateCommandFromConnection(DbConnection con)
    {
        DbCommand command = base.CreateCommandFromConnection(con);
        if (command is OracleCommand oracleCommand)
        {
            // ALL_TAB_COLUMNS.DATA_DEFAULT is LONG; ODP.NET returns an empty
            // string for LONG columns unless an initial fetch size is set.
            oracleCommand.InitialLONGFetchSize = 1_048_576;
        }

        return command;
    }

    public override async Task DbSpecificImportPart(IImportJob importJob, string randName, Action<string>? progress, bool tableExists = false)
    {
        try
        {
            using var conn = GetConnection(Connection.Database, pooling: false);
            if (conn is OracleConnection oracleConnection)
            {
                conn.Open();
                await OracleImportHelper.OracleImportExecute(oracleConnection, importJob, randName, progress, tableExists);
                conn.Close();
            }
        }
        catch (Exception ex)
        {
            progress?.Invoke($"[ERROR] {ex.Message}");
        }
    }

    protected override string GetSqlTablesAndOtherObjects(string dbName)
    {
        // Column contract (LoadDatabaseObject): 0 id, 1 name, 2 description,
        // 3 schema, 4 type, 5 owner, 6 created, 7 parent name (unused here,
        // NULL), 8 catalog status (Oracle STATUS, read generically when present).
        // The type whitelist keeps the tree free of system/internal objects the
        // driver cannot browse or script; comments come from ALL_TAB_COMMENTS.
        return
        """
            SELECT
                O.OBJECT_ID
                , O.OBJECT_NAME
                , C.COMMENTS AS DESC_
                , O.OWNER AS SCHEMA_
                , O.OBJECT_TYPE
                , O.OWNER AS SCHEMA_
                , O.CREATED
                , NULL AS PARENT_NAME
                , O.STATUS
            FROM
                ALL_OBJECTS O
            LEFT JOIN ALL_TAB_COMMENTS C
                ON C.OWNER = O.OWNER
               AND C.TABLE_NAME = O.OBJECT_NAME
               AND C.TABLE_TYPE = CASE O.OBJECT_TYPE
                        WHEN 'TABLE' THEN 'TABLE'
                        WHEN 'VIEW' THEN 'VIEW'
                        WHEN 'MATERIALIZED VIEW' THEN 'MATERIALIZED VIEW'
                        ELSE ''
                    END
            WHERE
                O.OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW','PROCEDURE','FUNCTION','PACKAGE','PACKAGE BODY','TYPE','SEQUENCE','SYNONYM','TRIGGER','INDEX')
                -- A materialized view's backing table shares its name in
                -- ALL_OBJECTS; the name-keyed catalog dictionary can hold only
                -- one of them, and the MATERIALIZED VIEW row must win.
                AND NOT (
                    O.OBJECT_TYPE = 'TABLE'
                    AND EXISTS (
                        SELECT 1 FROM ALL_OBJECTS MV
                        WHERE MV.OWNER = O.OWNER
                          AND MV.OBJECT_NAME = O.OBJECT_NAME
                          AND MV.OBJECT_TYPE = 'MATERIALIZED VIEW'
                    )
                )
            UNION ALL
            -- Partitions/subpartitions are not ALL_OBJECTS rows; they ride
            -- along with the parent table name in the parent slot (index 7)
            -- so the tree can nest them under their table.
            SELECT
                T.OBJECT_ID
                , P.TABLE_NAME || '.' || P.PARTITION_NAME
                , NULL AS DESC_
                , P.TABLE_OWNER AS SCHEMA_
                , 'PARTITION' AS OBJECT_TYPE
                , P.TABLE_OWNER AS OWNER
                , T.CREATED
                , P.TABLE_NAME AS PARENT_NAME
                , 'VALID' AS STATUS
            FROM ALL_TAB_PARTITIONS P
            JOIN ALL_OBJECTS T
                ON T.OWNER = P.TABLE_OWNER
               AND T.OBJECT_NAME = P.TABLE_NAME
               AND T.OBJECT_TYPE = 'TABLE'
            UNION ALL
            SELECT
                T.OBJECT_ID
                , S.TABLE_NAME || '.' || S.SUBPARTITION_NAME
                , NULL AS DESC_
                , S.TABLE_OWNER AS SCHEMA_
                , 'SUBPARTITION' AS OBJECT_TYPE
                , S.TABLE_OWNER AS OWNER
                , T.CREATED
                , S.TABLE_NAME AS PARENT_NAME
                , 'VALID' AS STATUS
            FROM ALL_TAB_SUBPARTITIONS S
            JOIN ALL_OBJECTS T
                ON T.OWNER = S.TABLE_OWNER
               AND T.OBJECT_NAME = S.TABLE_NAME
               AND T.OBJECT_TYPE = 'TABLE'
            ORDER BY
                4, 5, 2
            """;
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
        if (con is OracleConnection oracleConnection)
        {
            _version = OracleVersionInfo.Parse(con.ServerVersion);
            databases.Add((oracleConnection.DatabaseName, "SCHEMA"));
        }
        con.Close();
        return databases;
    }

    // Full Oracle type spelling for a COL/TAB_COLUMNS-shaped alias (alias "COL"):
    // CHAR/BYTE length semantics, NUMBER(p,s), TIMESTAMP(p) with time zone, RAW length.
    private const string OracleColumnTypeExpression = """
        CASE
            WHEN COL.DATA_TYPE LIKE 'TIMESTAMP%'
                AND INSTR(COL.DATA_TYPE, '(') > 0
                THEN COL.DATA_TYPE
            WHEN COL.DATA_TYPE LIKE 'TIMESTAMP%'
                AND COL.DATA_SCALE IS NOT NULL
                THEN CASE
                    WHEN COL.DATA_TYPE = 'TIMESTAMP'
                        THEN COL.DATA_TYPE || '(' || TO_CHAR(COL.DATA_SCALE) || ')'
                    ELSE 'TIMESTAMP(' || TO_CHAR(COL.DATA_SCALE) || ')' || SUBSTR(COL.DATA_TYPE, 10)
                END
            ELSE COL.DATA_TYPE ||
                CASE
                    WHEN COL.DATA_TYPE IN ('CHAR', 'NCHAR', 'VARCHAR2', 'NVARCHAR2')
                        AND COALESCE(COL.CHAR_LENGTH, 0) > 0
                        THEN '(' || TO_CHAR(COL.CHAR_LENGTH) ||
                            CASE WHEN COL.CHAR_USED = 'C' THEN ' CHAR' ELSE '' END || ')'
                    WHEN COL.DATA_TYPE = 'RAW'
                        AND COALESCE(COL.DATA_LENGTH, 0) > 0
                        THEN '(' || TO_CHAR(COL.DATA_LENGTH) || ')'
                    WHEN COL.DATA_TYPE = 'NUMBER'
                        AND COL.DATA_PRECISION IS NOT NULL
                        AND COALESCE(COL.DATA_SCALE, 0) > 0
                        THEN '(' || TO_CHAR(COL.DATA_PRECISION) || ',' || TO_CHAR(COL.DATA_SCALE) || ')'
                    WHEN COL.DATA_TYPE = 'NUMBER'
                        AND COL.DATA_PRECISION IS NOT NULL
                        THEN '(' || TO_CHAR(COL.DATA_PRECISION) || ')'
                    ELSE ''
                END
        END
        """;

    protected override string GetSqlOfColumns(string dbName)
    {
        // Column contract (LoadColumns): 0 object id, 1 name, 2 description,
        // 3 full type, 4 not-null flag, 5 default value.
        // DATA_DEFAULT is a LONG column: it may only be selected plain (any
        // CASE/concat/cast over it raises ORA-00932), so the default stays
        // undecorated and the 12.2+ IDENTITY marker rides on the type string
        // next to the NOT NULL suffix instead. IDENTITY_COLUMN exists from
        // 12.2; older (or not-yet-detected) versions skip the suffix.
        string identitySuffix = _version.SupportsDefaultOnNull
            ? "CASE WHEN COL.IDENTITY_COLUMN = 'YES' THEN ' IDENTITY' ELSE '' END"
            : "''";

        return
        $"""
            SELECT
                OB.OBJECT_ID
                , COL.COLUMN_NAME
                , CC.COMMENTS AS DESC_
                , {OracleColumnTypeExpression} || CASE WHEN COL.NULLABLE = 'N' THEN ' NOT NULL' ELSE '' END || {identitySuffix} AS FORMAT_TYPE
                , CASE WHEN COL.NULLABLE = 'N' THEN 1 ELSE 0 END AS ATTNOTNULL
                , COL.DATA_DEFAULT AS COLDEFAULT
            FROM
                ALL_TAB_COLUMNS COL
            JOIN ALL_OBJECTS OB
                ON COL.OWNER = OB.OWNER
               AND COL.TABLE_NAME = OB.OBJECT_NAME
               AND OB.OBJECT_TYPE IN ('TABLE','VIEW','MATERIALIZED VIEW')
               AND NOT (
                    OB.OBJECT_TYPE = 'TABLE'
                    AND EXISTS (
                        SELECT 1 FROM ALL_OBJECTS MV
                        WHERE MV.OWNER = OB.OWNER
                          AND MV.OBJECT_NAME = OB.OBJECT_NAME
                          AND MV.OBJECT_TYPE = 'MATERIALIZED VIEW'
                    )
               )
            LEFT JOIN ALL_COL_COMMENTS CC
                ON CC.OWNER = COL.OWNER
               AND CC.TABLE_NAME = COL.TABLE_NAME
               AND CC.COLUMN_NAME = COL.COLUMN_NAME
            ORDER BY
                OB.OBJECT_ID, COL.COLUMN_ID
            """;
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

    // Argument/return type spelling for an ALL_ARGUMENTS alias "A" (port of
    // buildOracleArgumentTypeExpression from the VS Code companion).
    private const string OracleArgumentTypeExpression = """
        CASE
            WHEN A.DATA_TYPE IN ('CHAR', 'NCHAR', 'VARCHAR2', 'NVARCHAR2')
                AND COALESCE(A.CHAR_LENGTH, 0) > 0
                THEN A.DATA_TYPE || '(' || TO_CHAR(A.CHAR_LENGTH) || ')'
            WHEN A.DATA_TYPE = 'RAW'
                AND COALESCE(A.DATA_LENGTH, 0) > 0
                THEN A.DATA_TYPE || '(' || TO_CHAR(A.DATA_LENGTH) || ')'
            WHEN A.DATA_TYPE = 'NUMBER'
                AND A.DATA_PRECISION IS NOT NULL
                AND COALESCE(A.DATA_SCALE, 0) > 0
                THEN A.DATA_TYPE || '(' || TO_CHAR(A.DATA_PRECISION) || ',' || TO_CHAR(A.DATA_SCALE) || ')'
            WHEN A.DATA_TYPE = 'NUMBER'
                AND A.DATA_PRECISION IS NOT NULL
                THEN A.DATA_TYPE || '(' || TO_CHAR(A.DATA_PRECISION) || ')'
            WHEN A.DATA_TYPE IS NOT NULL
                THEN A.DATA_TYPE
            WHEN A.TYPE_OWNER IS NOT NULL AND A.TYPE_NAME IS NOT NULL
                THEN A.TYPE_OWNER || '.' || A.TYPE_NAME
            ELSE 'UNKNOWN'
        END
        """;

    protected override string? GetProceduresSql(string database, string objectFilterName)
    {
        // Cache contract (DatabaseCacheManager procedure branch): 0 schema,
        // 1 full source text, 2 id, 3 return type, 4 execute-as-owner,
        // 5 description, 6 signature "NAME(arg, ...)", 7 arguments, 8 language.
        // ALL_SOURCE is one row per line and LISTAGG overflows at 4000 chars
        // (ORA-01489 on larger units), so owned routines take their source from
        // DBMS_METADATA.GET_DDL (proven past 4000 chars on 23ai); routines owned
        // by other schemas fall back to the LISTAGG aggregate, which is what
        // ALL_SOURCE visibility allows there anyway.
        return
            $"""
            WITH ROUTINE_ARGUMENTS AS (
                SELECT
                    A.OWNER
                    , A.OBJECT_NAME
                    , LISTAGG(
                        TRIM(
                            CASE
                                WHEN UPPER(COALESCE(A.IN_OUT, 'IN')) = 'OUT' THEN 'OUT '
                                WHEN UPPER(COALESCE(A.IN_OUT, 'IN')) IN ('IN/OUT', 'IN OUT') THEN 'IN OUT '
                                ELSE ''
                            END ||
                            CASE
                                WHEN A.ARGUMENT_NAME IS NOT NULL THEN A.ARGUMENT_NAME || ' '
                                ELSE ''
                            END ||
                            {OracleArgumentTypeExpression}
                        ),
                        ', '
                    ) WITHIN GROUP (ORDER BY A.POSITION, A.SEQUENCE) AS ARGUMENT_SIGNATURE
                FROM ALL_ARGUMENTS A
                WHERE A.PACKAGE_NAME IS NULL
                  AND A.DATA_LEVEL = 0
                  AND A.POSITION > 0
                GROUP BY A.OWNER, A.OBJECT_NAME
            ),
            ROUTINE_RETURNS AS (
                SELECT
                    A.OWNER
                    , A.OBJECT_NAME
                    , {OracleArgumentTypeExpression} AS RETURN_TYPE
                FROM ALL_ARGUMENTS A
                JOIN ALL_OBJECTS O
                    ON O.OWNER = A.OWNER
                   AND O.OBJECT_NAME = A.OBJECT_NAME
                   AND O.OBJECT_TYPE = 'FUNCTION'
                WHERE A.PACKAGE_NAME IS NULL
                  AND A.DATA_LEVEL = 0
                  AND A.POSITION = 0
            )
            SELECT
                O.OWNER
                , CASE
                    WHEN O.OWNER = SYS_CONTEXT('USERENV', 'SESSION_USER')
                        THEN DBMS_METADATA.GET_DDL(O.OBJECT_TYPE, O.OBJECT_NAME, O.OWNER)
                    ELSE (
                        SELECT LISTAGG(S.TEXT, CHR(10)) WITHIN GROUP (ORDER BY S.LINE)
                        FROM ALL_SOURCE S
                        WHERE S.OWNER = O.OWNER
                          AND S.NAME = O.OBJECT_NAME
                          AND S.TYPE = O.OBJECT_TYPE
                    )
                  END AS SOURCE_TEXT
                , CAST(-1 AS NUMBER(9)) AS OBJECT_ID
                , R.RETURN_TYPE
                , CASE WHEN P.AUTHID = 'CURRENT_USER' THEN 1 ELSE 0 END AS EXECUTE_AS_OWNER
                , CAST(NULL AS VARCHAR2(4000)) AS DESC_
                , O.OBJECT_NAME || '(' || NVL(A.ARGUMENT_SIGNATURE, '') || ')' AS SIGNATURE
                , A.ARGUMENT_SIGNATURE
                , 'PL/SQL' AS LANGUAGE
            FROM ALL_OBJECTS O
            LEFT JOIN ALL_PROCEDURES P
                ON P.OWNER = O.OWNER
               AND P.OBJECT_NAME = O.OBJECT_NAME
               AND P.OBJECT_TYPE = O.OBJECT_TYPE
            LEFT JOIN ROUTINE_ARGUMENTS A
                ON A.OWNER = O.OWNER
               AND A.OBJECT_NAME = O.OBJECT_NAME
            LEFT JOIN ROUTINE_RETURNS R
                ON R.OWNER = O.OWNER
               AND R.OBJECT_NAME = O.OBJECT_NAME
            WHERE O.OBJECT_TYPE IN ('PROCEDURE', 'FUNCTION')
            ORDER BY O.OWNER, O.OBJECT_NAME
            """;
    }

    protected override string? GetViewsSql(string database, string objectFilterName)
    {
        // Cache contract (view branch): 0 schema, 1 name, 2 source text.
        // Views keep TEXT_VC (definition search only; the DDL tab fetches the
        // full DDL on demand); materialized views have no TEXT_VC twin, so
        // their source is the DBMS_METADATA DDL.
        return
            """
            SELECT OWNER, VIEW_NAME, CAST(NVL(TEXT_VC, '') AS CLOB) AS SOURCE_TEXT
            FROM ALL_VIEWS
            UNION ALL
            SELECT OWNER, MVIEW_NAME, CAST(DBMS_METADATA.GET_DDL('MATERIALIZED VIEW', MVIEW_NAME, OWNER) AS CLOB) AS SOURCE_TEXT
            FROM ALL_MVIEWS
            ORDER BY 1, 2
            """;
    }

    protected override string? GetExternalTableSql(string database)
    {
        // Oracle external tables are not exposed by this driver.
        return null;
    }

    protected override string? GetSynonymSql(string database)
    {
        // Cache contract: schema, name, referenced object, ref part 1, ref part 2.
        return
            """
            SELECT OWNER
                 , SYNONYM_NAME
                 , TABLE_NAME
                 , TABLE_OWNER
                 , DB_LINK
              FROM ALL_SYNONYMS
            """;
    }

    public override IEnumerable<DatabaseForeignKey> GetForeignKeys(string database, string schema, string? table)
    {
        var rows = new List<(string, string, string, string, string, string?, string?)>();
        using DbConnection con = GetConnection(database, pooling: false);
        con.Open();
        using DbCommand cmd = con.CreateCommand();
        if (cmd is OracleCommand oracleCommand)
        {
            // :table is referenced twice; positional binding would raise ORA-01745.
            oracleCommand.BindByName = true;
        }

        cmd.CommandText =
            """
            SELECT
                src.CONSTRAINT_NAME
                , src.TABLE_NAME
                , scc.COLUMN_NAME
                , ref.TABLE_NAME
                , rcc.COLUMN_NAME
                , CAST(NULL AS VARCHAR2(128))
                , ref.OWNER
            FROM ALL_CONSTRAINTS src
            JOIN ALL_CONS_COLUMNS scc
                ON scc.OWNER = src.OWNER
               AND scc.CONSTRAINT_NAME = src.CONSTRAINT_NAME
            JOIN ALL_CONSTRAINTS ref
                ON ref.OWNER = src.R_OWNER
               AND ref.CONSTRAINT_NAME = src.R_CONSTRAINT_NAME
            JOIN ALL_CONS_COLUMNS rcc
                ON rcc.OWNER = ref.OWNER
               AND rcc.CONSTRAINT_NAME = ref.CONSTRAINT_NAME
               AND rcc.POSITION = scc.POSITION
            WHERE src.CONSTRAINT_TYPE = 'R'
              AND UPPER(src.OWNER) = UPPER(:p_owner)
              AND (:p_table IS NULL OR UPPER(src.TABLE_NAME) = UPPER(:p_table))
            ORDER BY src.CONSTRAINT_NAME, scc.POSITION
            """;
        DbParameter schemaParameter = cmd.CreateParameter();
        schemaParameter.ParameterName = "p_owner";
        schemaParameter.DbType = DbType.String;
        schemaParameter.Value = schema;
        cmd.Parameters.Add(schemaParameter);

        DbParameter tableParameter = cmd.CreateParameter();
        tableParameter.ParameterName = "p_table";
        tableParameter.DbType = DbType.String;
        tableParameter.Value = string.IsNullOrWhiteSpace(table) ? DBNull.Value : table;
        cmd.Parameters.Add(tableParameter);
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
