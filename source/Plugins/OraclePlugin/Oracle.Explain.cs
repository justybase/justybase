using System.Data;
using System.Data.Common;
using System.Globalization;
using JustyBase.PluginCommon.Contracts;
using Oracle.ManagedDataAccess.Client;

namespace OraclePlugin;

// Oracle explain support: EXPLAIN PLAN into PLAN_TABLE (created on demand),
// EXPLAIN ANALYZE actuals through DBMS_SQL + GATHER_PLAN_STATISTICS, and
// cached-plan readback through DBMS_XPLAN. Port of the VS Code extensions/oracle
// explain provider (oracleExplainParser.ts): unique JBEXPLAIN statement ids,
// serialized explains (one in flight per driver instance, so PLAN_TABLE rows
// of concurrent explains can never cross-read), and loud failures instead of
// silent fallbacks when privileges are missing.
public partial class Oracle : IExplainTuningAdvisor
{
    private readonly object _explainLock = new();

    // Column list of Oracle's utlxplan.sql PLAN_TABLE (plain types; the storage
    // clauses of the shipped script are intentionally not reproduced).
    private const string PlanTableDdl = """
        CREATE TABLE plan_table (
            statement_id VARCHAR2(30),
            plan_id NUMBER,
            timestamp DATE,
            remarks VARCHAR2(4000),
            operation VARCHAR2(30),
            options VARCHAR2(255),
            object_node VARCHAR2(128),
            object_owner VARCHAR2(128),
            object_name VARCHAR2(128),
            object_alias VARCHAR2(261),
            object_instance NUMBER,
            object_type VARCHAR2(30),
            optimizer VARCHAR2(255),
            search_columns NUMBER,
            id NUMBER,
            parent_id NUMBER,
            depth NUMBER,
            position NUMBER,
            cost NUMBER,
            cardinality NUMBER,
            bytes NUMBER,
            other_tag VARCHAR2(255),
            partition_start VARCHAR2(255),
            partition_stop VARCHAR2(255),
            partition_id NUMBER,
            other LONG,
            distribution VARCHAR2(30),
            cpu_cost NUMBER,
            io_cost NUMBER,
            temp_space NUMBER,
            access_predicates VARCHAR2(4000),
            filter_predicates VARCHAR2(4000),
            projection VARCHAR2(4000),
            time NUMBER,
            qblock_name VARCHAR2(128),
            other_xml CLOB
        )
        """;

    /// <summary>Unique explain statement id fitting PLAN_TABLE.STATEMENT_ID (VARCHAR2(30)).</summary>
    internal static string NewExplainStatementId()
        => "JB" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..28].ToUpperInvariant();

    /// <summary>
    /// Runs EXPLAIN PLAN for a single SELECT/DML statement and returns the
    /// DBMS_XPLAN tabular text. Creates PLAN_TABLE in the connected schema
    /// when it is missing.
    /// </summary>
    public string ExplainPlanText(string sql)
    {
        string statement = PrepareSingleStatement(sql);
        lock (_explainLock)
        {
            string statementId = NewExplainStatementId();
            using DbConnection connection = GetConnection(Database, pooling: false);
            connection.Open();
            EnsurePlanTable(connection);
            ExecuteNonQuery(connection, $"EXPLAIN PLAN SET STATEMENT_ID = '{statementId}' FOR {statement}");
            try
            {
                return ReadPlanOutput(connection,
                    $"SELECT PLAN_TABLE_OUTPUT FROM TABLE(DBMS_XPLAN.DISPLAY(NULL, '{statementId}', 'ALL'))");
            }
            finally
            {
                TryDeletePlanRows(connection, statementId);
            }
        }
    }

    /// <summary>
    /// EXPLAIN ANALYZE: executes the statement for real through DBMS_SQL with
    /// GATHER_PLAN_STATISTICS and reads back estimated vs. actual rows/elapsed
    /// time from V$SQL_PLAN_STATISTICS, rendered in the DBMS_XPLAN pipe format
    /// (with A-Rows/A-Time columns). Single statements only; PL/SQL blocks
    /// execute but generally produce no inner statistics rows. Requires
    /// privileges to read V$SQL_PLAN_STATISTICS (SELECT_CATALOG_ROLE or
    /// equivalent) — failures surface as the provider exception, loudly.
    /// </summary>
    public string ExplainAnalyzeText(string sql)
    {
        string statement = PrepareSingleStatement(sql);
        lock (_explainLock)
        {
            string statementId = NewExplainStatementId();
            string marker = $"JBEXPLAIN:{statementId}";
            string hinted = InsertGatherHintAndMarker(statement, marker);
            using DbConnection connection = GetConnection(Database, pooling: false);
            connection.Open();
            ExecuteNonQuery(connection, BuildAnalyzeBlock(hinted, IsQueryStatement(statement)));
            return ReadAnalyzeRows(connection, statementId);
        }
    }

    /// <summary>
    /// Finds the SQL_ID of an executed statement by a unique text fragment
    /// (for example a marker comment). Returns null when nothing matches or
    /// the text is not visible to the connected user.
    /// </summary>
    public string? FindSqlIdByText(string fragment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragment);
        using DbConnection connection = GetConnection(Database, pooling: false);
        connection.Open();
        using DbCommand cmd = connection.CreateCommand();
        if (cmd is OracleCommand oracleCommand)
        {
            oracleCommand.BindByName = true;
        }

        cmd.CommandText = """
            SELECT SQL_ID FROM V$SQL
            WHERE SQL_TEXT LIKE '%' || :p_fragment || '%'
              AND SQL_ID <> (SELECT SQL_ID FROM V$SESSION WHERE SID = SYS_CONTEXT('USERENV', 'SID'))
            ORDER BY LAST_ACTIVE_TIME DESC
            FETCH FIRST 1 ROW ONLY
            """;
        DbParameter parameter = cmd.CreateParameter();
        parameter.ParameterName = "p_fragment";
        parameter.DbType = DbType.String;
        parameter.Value = fragment;
        cmd.Parameters.Add(parameter);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Returns the cached execution plan text for a SQL_ID (DBMS_XPLAN.DISPLAY_CURSOR).</summary>
    public string GetCachedPlanText(string sqlId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqlId);
        if (!sqlId.All(c => char.IsLetterOrDigit(c)) || sqlId.Length > 13)
        {
            throw new ArgumentException($"Invalid Oracle SQL_ID: '{sqlId}'.", nameof(sqlId));
        }

        using DbConnection connection = GetConnection(Database, pooling: false);
        connection.Open();
        return ReadPlanOutput(connection,
            $"SELECT PLAN_TABLE_OUTPUT FROM TABLE(DBMS_XPLAN.DISPLAY_CURSOR('{sqlId}', NULL, 'ALL'))");
    }

    public IReadOnlyList<string> GetTuningHints(string planText, string? sql)
        => OracleTuningAdvisor.AnalyzePlanText(planText, sql)
            .Select(hint => $"[{hint.Id}] {hint.Title}: {hint.Summary}")
            .ToList();

    private static string PrepareSingleStatement(string sql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        string statement = sql.Trim().TrimEnd(';').Trim();
        if (statement.Length == 0)
        {
            throw new ArgumentException("An empty statement cannot be explained.", nameof(sql));
        }

        string firstWord = new string(statement.TakeWhile(static c => !char.IsWhiteSpace(c)).ToArray());
        if (firstWord is not ("SELECT" or "WITH" or "INSERT" or "UPDATE" or "DELETE" or "MERGE"))
        {
            throw new ArgumentException(
                $"EXPLAIN supports single SELECT/DML statements, not '{firstWord}'.", nameof(sql));
        }

        return statement;
    }

    private void EnsurePlanTable(DbConnection connection)
    {
        using DbCommand check = connection.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM USER_TABLES WHERE TABLE_NAME = 'PLAN_TABLE'";
        long count = Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (count == 0)
        {
            ExecuteNonQuery(connection, PlanTableDdl);
        }
    }

    private static string ReadPlanOutput(DbConnection connection, string sql)
    {
        using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        using DbDataReader reader = cmd.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
        {
            lines.Add(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
        }

        return string.Join('\n', lines);
    }

    private static void TryDeletePlanRows(DbConnection connection, string statementId)
    {
        try
        {
            ExecuteNonQuery(connection, $"DELETE FROM PLAN_TABLE WHERE STATEMENT_ID = '{statementId}'");
        }
        catch (DbException)
        {
            // Cleanup is best-effort; unique statement ids make leftovers harmless.
        }
    }

    private static void ExecuteNonQuery(DbConnection connection, string sql)
    {
        using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static bool IsQueryStatement(string sql)
        => sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
        || sql.StartsWith("WITH", StringComparison.OrdinalIgnoreCase);

    private static string BuildAnalyzeBlock(string hintedSql, bool isQuery)
    {
        string quoted = "'" + hintedSql.Replace("'", "''", StringComparison.Ordinal) + "'";
        var lines = new List<string>
        {
            "DECLARE",
            "  jb_cur NUMBER;",
            "  jb_ignored NUMBER;",
            "BEGIN",
            "  jb_cur := DBMS_SQL.OPEN_CURSOR;",
            $"  DBMS_SQL.PARSE(jb_cur, {quoted}, DBMS_SQL.NATIVE);",
            "  jb_ignored := DBMS_SQL.EXECUTE(jb_cur);",
        };
        if (isQuery)
        {
            lines.Add("  LOOP");
            lines.Add("    EXIT WHEN DBMS_SQL.FETCH_ROWS(jb_cur) = 0;");
            lines.Add("  END LOOP;");
        }

        lines.Add("  DBMS_SQL.CLOSE_CURSOR(jb_cur);");
        lines.Add("END;");
        return string.Join('\n', lines);
    }

    private string ReadAnalyzeRows(DbConnection connection, string statementId)
    {
        using DbCommand cmd = connection.CreateCommand();
        if (cmd is OracleCommand oracleCommand)
        {
            oracleCommand.BindByName = true;
        }

        cmd.CommandText = """
            WITH target AS (
              SELECT SQL_ID, CHILD_NUMBER FROM V$SQL
              WHERE SQL_TEXT LIKE :p_marker
                AND SQL_ID <> (SELECT SQL_ID FROM V$SESSION WHERE SID = SYS_CONTEXT('USERENV', 'SID'))
                -- The DBMS_SQL wrapper block also contains the marker (inside
                -- its quoted statement text) and finishes after the inner
                -- statement, so it would win the recency ordering; anonymous
                -- blocks have no V$SQL_PLAN rows to join against.
                AND SQL_TEXT NOT LIKE '%DBMS_SQL.PARSE%'
              ORDER BY LAST_ACTIVE_TIME DESC
              FETCH FIRST 1 ROW ONLY
            )
            SELECT p.ID, p.DEPTH, p.OPERATION, p.OPTIONS, p.OBJECT_NAME,
                   p.CARDINALITY, p.BYTES, p.COST, p.CPU_COST, p.TIME,
                   s.LAST_OUTPUT_ROWS, s.LAST_ELAPSED_TIME
            FROM V$SQL_PLAN p
            JOIN target t ON t.SQL_ID = p.SQL_ID AND t.CHILD_NUMBER = p.CHILD_NUMBER
            LEFT JOIN V$SQL_PLAN_STATISTICS s
              ON s.SQL_ID = p.SQL_ID AND s.CHILD_NUMBER = p.CHILD_NUMBER AND s.OPERATION_ID = p.ID
            ORDER BY p.ID
            """;
        DbParameter markerParameter = cmd.CreateParameter();
        markerParameter.ParameterName = "p_marker";
        markerParameter.DbType = DbType.String;
        markerParameter.Value = $"%JBEXPLAIN:{statementId}%";
        cmd.Parameters.Add(markerParameter);

        var rows = new List<(int Id, int Depth, string Operation, string Name, string Rows, string Bytes, string Cost, string Time, string ActualRows, string ActualMs)>();
        long rootCpu = 0;
        using (DbDataReader reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                long cpuCost = reader.IsDBNull(8) ? 0 : Convert.ToInt64(reader.GetValue(8), CultureInfo.InvariantCulture);
                if (rows.Count == 0)
                {
                    rootCpu = cpuCost;
                }

                string actualRows = reader.IsDBNull(10) ? string.Empty : Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture) ?? string.Empty;
                string actualMs = reader.IsDBNull(11)
                    ? string.Empty
                    : (Convert.ToDouble(reader.GetValue(11), CultureInfo.InvariantCulture) / 1000).ToString("0.###", CultureInfo.InvariantCulture);
                long cpuPercent = rootCpu > 0 ? (long)Math.Round(cpuCost * 100.0 / rootCpu) : 0;
                rows.Add((
                    reader.IsDBNull(0) ? 0 : Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                    $"{TextOr(reader, 2)} {TextOr(reader, 3)}".Trim(),
                    TextOr(reader, 4),
                    NumberOr(reader, 5),
                    NumberOr(reader, 6),
                    $"{NumberOr(reader, 7)} ({cpuPercent})",
                    TextOr(reader, 9),
                    actualRows,
                    actualMs));
            }
        }

        if (rows.Count == 0)
        {
            throw new InvalidOperationException(
                "EXPLAIN ANALYZE found no executed-plan statistics in V$SQL_PLAN_STATISTICS. " +
                "The connected user needs SELECT_CATALOG_ROLE (or equivalent) to read executed-plan statistics.");
        }

        var lines = new List<string>
        {
            "| Id  | Operation | Name | Rows | Bytes | Cost (%CPU) | Time | A-Rows | A-Time (ms) |",
            "|----:|-----------|------|-----:|------:|-------------|------|-------:|------------:|",
        };
        foreach (var row in rows)
        {
            string indent = new string(' ', row.Depth);
            lines.Add(
                $"| {row.Id} |{indent}{row.Operation} | {row.Name} | {row.Rows} | {row.Bytes} | {row.Cost} | {row.Time} | {row.ActualRows} | {row.ActualMs} |");
        }

        return string.Join('\n', lines);
    }

    private static string TextOr(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? string.Empty : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture) ?? string.Empty;

    private static string NumberOr(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal)
            ? string.Empty
            : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture).ToString("#,##0", CultureInfo.InvariantCulture);

    // Port of insertGatherHintAndMarker: inserts /*+ GATHER_PLAN_STATISTICS */
    // plus a unique marker comment after the first top-level DML/SELECT
    // keyword so the executed statement can be found again in V$SQL.
    private static string InsertGatherHintAndMarker(string sql, string marker)
    {
        string markerComment = $"/*{marker}*/";
        int depth = 0;
        for (int index = 0; index < sql.Length; index++)
        {
            char c = sql[index];
            if (c == '\'')
            {
                index++;
                while (index < sql.Length)
                {
                    if (sql[index] == '\'')
                    {
                        if (index + 1 < sql.Length && sql[index + 1] == '\'')
                        {
                            index += 2;
                            continue;
                        }

                        break;
                    }

                    index++;
                }

                continue;
            }

            if (c == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
            {
                while (index < sql.Length && sql[index] != '\n')
                {
                    index++;
                }

                continue;
            }

            if (c == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
            {
                index += 2;
                while (index + 1 < sql.Length && !(sql[index] == '*' && sql[index + 1] == '/'))
                {
                    index++;
                }

                index++;
                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && (index == 0 || !IsSqlWordChar(sql[index - 1])))
            {
                foreach (string keyword in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE" })
                {
                    if (sql.AsSpan(index).StartsWith(keyword, StringComparison.OrdinalIgnoreCase)
                        && (index + keyword.Length >= sql.Length || !IsSqlWordChar(sql[index + keyword.Length])))
                    {
                        int at = index + keyword.Length;
                        return $"{sql[..at]} /*+ GATHER_PLAN_STATISTICS */ {markerComment}{sql[at..]}";
                    }
                }
            }
        }

        return $"{markerComment} {sql}";
    }

    private static bool IsSqlWordChar(char c)
        => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';
}
