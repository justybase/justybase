using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Models;
using Oracle.ManagedDataAccess.Client;

namespace OraclePlugin;

// Session-level behavior for the Oracle driver: post-connect session state
// (current schema, NLS parameters, DBMS_OUTPUT), statement-output capture
// after PL/SQL execution, PL/SQL error positions/compiler diagnostics, and
// cross-session SQL cancel (ALTER SYSTEM CANCEL SQL, 18c+).
public partial class Oracle
{
    private bool _statementOutputEnabled = true;

    /// <summary>Whether DBMS_OUTPUT lines are drained into the output log after PL/SQL statements.</summary>
    public bool StatementOutputEnabled => _statementOutputEnabled;

    public void ConfigureOpenConnection(DbConnection connection)
    {
        if (connection is not OracleConnection)
        {
            return;
        }

        // Enable DBMS_OUTPUT buffering so PUT_LINE output can be drained by
        // OnStatementExecuted after PL/SQL blocks run on this session.
        ExecuteSessionStatement(connection, "BEGIN DBMS_OUTPUT.ENABLE(1000000); END;");

        string? currentSchema = CleanOption(_oracleOptions?.CurrentSchema);
        if (currentSchema is not null)
        {
            ExecuteSessionStatement(connection, $"ALTER SESSION SET CURRENT_SCHEMA = {QuoteNameIfNeeded(currentSchema)}");
        }

        ApplyNlsSessionStatement(connection, "NLS_DATE_FORMAT", _oracleOptions?.NlsDateFormat);
        ApplyNlsSessionStatement(connection, "NLS_TIMESTAMP_FORMAT", _oracleOptions?.NlsTimestampFormat);
        ApplyNlsSessionStatement(connection, "NLS_LANGUAGE", _oracleOptions?.NlsLanguage);
        ApplyNlsSessionStatement(connection, "NLS_TERRITORY", _oracleOptions?.NlsTerritory);
    }

    public void SetStatementOutputEnabled(bool enabled)
    {
        _statementOutputEnabled = enabled;
    }

    public void OnStatementExecuted(DbConnection connection, string sql)
    {
        if (!_statementOutputEnabled || !IsPlSqlBlock(sql))
        {
            return;
        }

        try
        {
            foreach (string line in DrainDbmsOutput(connection))
            {
                DbMessageAction(line);
            }
        }
        catch (Exception)
        {
            // Output capture is best-effort; the statement itself already ran.
        }
    }

    /// <summary>
    /// Reads all buffered DBMS_OUTPUT lines from the session (equivalent of
    /// SQL*Plus <c>SET SERVEROUTPUT ON</c> output) and clears the buffer.
    /// Assumes DBMS_OUTPUT is enabled on the connection (see
    /// <see cref="ConfigureOpenConnection"/>).
    /// </summary>
    public IReadOnlyList<string> DrainDbmsOutput(DbConnection connection)
    {
        var lines = new List<string>();
        using DbCommand cmd = connection.CreateCommand();
        if (cmd is OracleCommand oracleCommand)
        {
            oracleCommand.BindByName = true;
        }

        cmd.CommandText =
            """
            DECLARE
                l_line VARCHAR2(32767);
                l_status NUMBER;
            BEGIN
                DBMS_OUTPUT.GET_LINE(l_line, l_status);
                :p_status := l_status;
                :p_line := l_line;
            END;
            """;

        DbParameter statusParameter = cmd.CreateParameter();
        statusParameter.ParameterName = "p_status";
        statusParameter.DbType = DbType.Int32;
        statusParameter.Direction = ParameterDirection.Output;
        cmd.Parameters.Add(statusParameter);

        DbParameter lineParameter = cmd.CreateParameter();
        lineParameter.ParameterName = "p_line";
        lineParameter.DbType = DbType.String;
        lineParameter.Size = 32767;
        lineParameter.Direction = ParameterDirection.Output;
        cmd.Parameters.Add(lineParameter);

        for (int i = 0; i < 10_000; i++)
        {
            cmd.ExecuteNonQuery();
            int status = statusParameter.Value is null or DBNull
                ? 1
                : Convert.ToInt32(statusParameter.Value, CultureInfo.InvariantCulture);
            if (status != 0)
            {
                break;
            }

            lines.Add(lineParameter.Value as string ?? Convert.ToString(lineParameter.Value, CultureInfo.InvariantCulture) ?? string.Empty);
        }

        return lines;
    }

    /// <summary>
    /// True when the statement is an anonymous PL/SQL block (optionally
    /// labelled, possibly comment-prefixed) — the shape that produces
    /// DBMS_OUTPUT lines.
    /// </summary>
    public static bool IsPlSqlBlock(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return false;
        }

        int i = 0;
        while (i < sql.Length)
        {
            while (i < sql.Length && char.IsWhiteSpace(sql[i]))
            {
                i++;
            }

            if (i + 1 < sql.Length && sql[i] == '-' && sql[i + 1] == '-')
            {
                int endOfLine = sql.IndexOf('\n', i);
                i = endOfLine < 0 ? sql.Length : endOfLine + 1;
                continue;
            }

            if (i + 1 < sql.Length && sql[i] == '/' && sql[i + 1] == '*')
            {
                int endOfComment = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = endOfComment < 0 ? sql.Length : endOfComment + 2;
                continue;
            }

            if (i + 1 < sql.Length && sql[i] == '<' && sql[i + 1] == '<')
            {
                int labelEnd = sql.IndexOf(">>", i + 2, StringComparison.Ordinal);
                if (labelEnd < 0)
                {
                    return false;
                }

                i = labelEnd + 2;
                continue;
            }

            break;
        }

        return IsWordAt(sql, i, "BEGIN") || IsWordAt(sql, i, "DECLARE");
    }

    public override (int position, int length) HandleExceptions(ReadOnlySpan<char> sqlText, Exception exception)
        => ParseOracleErrorPosition(exception.Message, sqlText.ToString());

    /// <summary>
    /// Maps an Oracle error message holding an explicit PL/SQL position
    /// (<c>ORA-06550: line 2, column 5</c>) to a 0-based offset/length inside
    /// the executed statement, for editor error highlighting. Returns
    /// (-1, -1) when the message carries no usable position.
    /// </summary>
    public static (int Position, int Length) ParseOracleErrorPosition(string? message, string sqlText)
    {
        if (string.IsNullOrWhiteSpace(message) || sqlText.Length == 0)
        {
            return (-1, -1);
        }

        Match match = Regex.Match(
            message,
            @"line\s+(?<line>\d+),\s*column\s+(?<col>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success
            || !int.TryParse(match.Groups["line"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int line)
            || !int.TryParse(match.Groups["col"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int column)
            || line < 1 || column < 1)
        {
            return (-1, -1);
        }

        int position = 0;
        int currentLine = 1;
        while (position < sqlText.Length && currentLine < line)
        {
            if (sqlText[position] == '\n')
            {
                currentLine++;
            }
            else if (sqlText[position] == '\r' && (position + 1 >= sqlText.Length || sqlText[position + 1] != '\n'))
            {
                currentLine++;
            }

            position++;
        }

        if (currentLine != line)
        {
            return (-1, -1);
        }

        position = Math.Min(sqlText.Length, position + (column - 1));
        int length = 0;
        while (position + length < sqlText.Length && IsErrorWordChar(sqlText[position + length]))
        {
            length++;
        }

        return (position, Math.Max(length, 1));
    }

    public IReadOnlyList<CompileErrorInfo> GetCompileErrorsForStatement(string sql)
    {
        (string ObjectType, string ObjectName)? unit = ParseCreateUnit(sql);
        if (unit is null)
        {
            return [];
        }

        var errors = new List<CompileErrorInfo>();
        using DbConnection connection = GetConnection(Database, pooling: false);
        connection.Open();
        using DbCommand cmd = connection.CreateCommand();
        if (cmd is OracleCommand oracleCommand)
        {
            oracleCommand.BindByName = true;
        }

        cmd.CommandText =
            """
            SELECT LINE, POSITION, TEXT
            FROM ALL_ERRORS
            WHERE OWNER = SYS_CONTEXT('USERENV', 'SESSION_USER')
              AND NAME = :p_name
              AND TYPE = :p_type
            ORDER BY LINE, POSITION
            """;
        DbParameter nameParameter = cmd.CreateParameter();
        nameParameter.ParameterName = "p_name";
        nameParameter.DbType = DbType.String;
        nameParameter.Value = unit.Value.ObjectName;
        cmd.Parameters.Add(nameParameter);

        DbParameter typeParameter = cmd.CreateParameter();
        typeParameter.ParameterName = "p_type";
        typeParameter.DbType = DbType.String;
        typeParameter.Value = unit.Value.ObjectType;
        cmd.Parameters.Add(typeParameter);

        using DbDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            errors.Add(new CompileErrorInfo(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetString(2).Trim()));
        }

        return errors;
    }

    /// <summary>
    /// Reads <c>SERIAL#</c> for a session from <c>V$SESSION</c>. Plain SQL is
    /// used on purpose: role privileges are disabled inside stored code, and
    /// the SID/SERIAL# pair is required to cancel or kill a specific session.
    /// </summary>
    public int GetSessionSerial(int sessionId)
    {
        ValidateSessionId(sessionId, nameof(sessionId));
        using DbConnection connection = GetConnection(Database, pooling: false);
        connection.Open();
        using DbCommand cmd = connection.CreateCommand();
        if (cmd is OracleCommand oracleCommand)
        {
            oracleCommand.BindByName = true;
        }

        cmd.CommandText = "SELECT SERIAL# FROM V$SESSION WHERE SID = :p_sid";
        DbParameter sidParameter = cmd.CreateParameter();
        sidParameter.ParameterName = "p_sid";
        sidParameter.DbType = DbType.Int32;
        sidParameter.Value = sessionId;
        cmd.Parameters.Add(sidParameter);

        object? serial = cmd.ExecuteScalar();
        if (serial is null or DBNull)
        {
            throw new InvalidOperationException($"Oracle session {sessionId} was not found in V$SESSION.");
        }

        return Convert.ToInt32(serial, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Cancels the SQL currently running in the given session with
    /// <c>ALTER SYSTEM CANCEL SQL</c> (available from Oracle 18c), issued from
    /// a separate connection so it can reach a session blocked in its own
    /// statement. Requires the <c>ALTER SYSTEM</c> privilege.
    /// </summary>
    public void CancelSessionSql(int sessionId, int serialNumber)
    {
        ValidateSessionId(sessionId, nameof(sessionId));
        ValidateSessionId(serialNumber, nameof(serialNumber));
        using DbConnection connection = GetConnection(Database, pooling: false);
        connection.Open();

        OracleVersionInfo serverVersion = OracleVersionInfo.Parse(connection.ServerVersion);
        if (!serverVersion.SupportsAlterSystemCancelSql)
        {
            throw new NotSupportedException(
                $"ALTER SYSTEM CANCEL SQL requires Oracle 18c or newer (server version '{connection.ServerVersion}').");
        }

        using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = string.Create(
            CultureInfo.InvariantCulture,
            $"ALTER SYSTEM CANCEL SQL '{sessionId},{serialNumber}'");
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Kills a session with <c>ALTER SYSTEM KILL SESSION</c> in its deferred
    /// form (no <c>IMMEDIATE</c>): with the managed driver, IMMEDIATE also
    /// tears down the calling connection. The victim session is terminated at
    /// its next call and its open work is rolled back. Requires the
    /// <c>ALTER SYSTEM</c> privilege.
    /// </summary>
    public void KillSessionSql(int sessionId, int serialNumber)
    {
        ValidateSessionId(sessionId, nameof(sessionId));
        ValidateSessionId(serialNumber, nameof(serialNumber));
        using DbConnection connection = GetConnection(Database, pooling: false);
        connection.Open();
        using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = string.Create(
            CultureInfo.InvariantCulture,
            $"ALTER SYSTEM KILL SESSION '{sessionId},{serialNumber}'");
        cmd.ExecuteNonQuery();
    }

    private void ApplyNlsSessionStatement(DbConnection connection, string parameterName, string? value)
    {
        string? clean = CleanOption(value);
        if (clean is not null)
        {
            ExecuteSessionStatement(connection, $"ALTER SESSION SET {parameterName} = '{EscapeSqlLiteralValue(clean)}'");
        }
    }

    private void ExecuteSessionStatement(DbConnection connection, string sql)
    {
        try
        {
            using DbCommand cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            DbMessageAction($"Oracle session initialization skipped ({sql}): {ex.Message}");
        }
    }

    private static void ValidateSessionId(int value, string parameterName)
    {
        if (value <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, value, "Oracle session id and serial number must be positive.");
        }
    }

    private static bool IsWordAt(string sql, int index, string word)
    {
        if (index + word.Length > sql.Length)
        {
            return false;
        }

        if (!sql.AsSpan(index, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int after = index + word.Length;
        return after >= sql.Length || !IsErrorWordChar(sql[after]);
    }

    private static bool IsErrorWordChar(char c)
        => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';

    private static (string ObjectType, string ObjectName)? ParseCreateUnit(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return null;
        }

        Match match = Regex.Match(
            sql,
            @"^\s*(?:--[^\n]*(?:\n|\z)|/\*.*?\*/|\s)*CREATE\s+(?:OR\s+REPLACE\s+)?(?:EDITIONABLE\s+|NONEDITIONABLE\s+)?(?<type>PACKAGE\s+BODY|PACKAGE|PROCEDURE|FUNCTION|TRIGGER|TYPE|VIEW)\s+(?<name>""[^""]+""|[A-Za-z0-9_$#]+(?:\s*\.\s*(?:""[^""]+""|[A-Za-z0-9_$#]+))*)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        string objectType = Regex.Replace(match.Groups["type"].Value, @"\s+", " ", RegexOptions.CultureInvariant).ToUpperInvariant();
        string qualifiedName = match.Groups["name"].Value;
        int lastDot = qualifiedName.LastIndexOf('.');
        string simpleName = lastDot >= 0 ? qualifiedName[(lastDot + 1)..] : qualifiedName;
        bool quoted = simpleName.StartsWith('"');
        simpleName = simpleName.Trim().Trim('"');
        string objectName = quoted ? simpleName : simpleName.ToUpperInvariant();
        return (objectType, objectName);
    }
}
