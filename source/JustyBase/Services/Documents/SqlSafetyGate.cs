using System.Text;
using System.Text.RegularExpressions;
using JustyBase.Common.Contracts;
using JustyBase.Helpers.Shared;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginCommon.Safety;

namespace JustyBase.Services.Documents;

/// <summary>Resolved safety settings of one saved connection.</summary>
public sealed record ConnectionSafetySettings(
    string ConnectionName,
    ConnectionSafetyMode Mode,
    ConnectionEnvironmentTag EnvironmentTag,
    bool RequireWhereForMutations)
{
    public static ConnectionSafetySettings NormalConnection { get; } =
        new(string.Empty, ConnectionSafetyMode.Normal, ConnectionEnvironmentTag.Unspecified, false);
}

/// <summary>Outcome of a safety evaluation over a classified script.</summary>
public enum SqlSafetyDecisionKind
{
    Allowed,
    Blocked,
    ConfirmationRequired
}

/// <summary>
/// The gate verdict plus the classifications it was computed from and a
/// user-facing explanation (empty when allowed without further action).
/// </summary>
public sealed record SqlSafetyDecision(
    SqlSafetyDecisionKind Kind,
    string Message,
    IReadOnlyList<SqlStatementClassification> Classifications)
{
    public bool IsAllowed => Kind != SqlSafetyDecisionKind.Blocked;
}

/// <summary>
/// Pure safety policy over classified statements: read-only connections reject
/// anything above read/metadata, production connections ask before mutating,
/// and an effective WHERE requirement rejects UPDATE/DELETE without a top-level
/// WHERE clause outright. The SQL text itself is never stored in messages —
/// only statement classes and counts.
/// </summary>
public static class SqlSafetyGate
{
    /// <summary>
    /// Classifies a script or script item for the gate. Control commands
    /// (<c>@sleep</c>, <c>@extract</c>, <c>@compress</c>,
    /// <c>@change_connection</c>, <c>declare &amp;var</c>) contribute no SQL
    /// statements, and inline export wrappers (<c>@expCsv</c>/<c>@expXlsx</c>)
    /// are classified by their inner SQL. Multi-statement batches are split, so
    /// a leading SELECT cannot hide a later DROP in single-command mode.
    /// </summary>
    public static IReadOnlyList<SqlStatementClassification> ClassifyStatements(string? sql, SqlDialect dialect)
        => ClassifySql(sql, dialect);

    public static ConnectionSafetySettings FromLoginData(LoginDataModel? loginData)
        => loginData is null
            ? ConnectionSafetySettings.NormalConnection
            : new ConnectionSafetySettings(
                loginData.ConnectionName,
                loginData.SafetyMode,
                loginData.EnvironmentTag,
                loginData.RequireWhereForMutationsEffective);

    public static ConnectionSafetySettings Resolve(IGeneralApplicationData? generalApplicationData, string? connectionName)
    {
        if (generalApplicationData is null || string.IsNullOrWhiteSpace(connectionName))
        {
            return ConnectionSafetySettings.NormalConnection;
        }

        return generalApplicationData.LoginDataDic.TryGetValue(connectionName.ToUpperInvariant(), out LoginDataModel? loginData)
            ? FromLoginData(loginData)
            : ConnectionSafetySettings.NormalConnection with { ConnectionName = connectionName };
    }

    public static SqlSafetyDecision Evaluate(
        ConnectionSafetySettings settings,
        IReadOnlyList<SqlStatementClassification> classifications)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(classifications);

        var statements = classifications.Where(static c => !c.IsEmpty).ToArray();
        if (statements.Length == 0)
        {
            return new(SqlSafetyDecisionKind.Allowed, string.Empty, classifications);
        }

        if (settings.RequireWhereForMutations)
        {
            var withoutWhere = statements.Where(static c => c.IsUpdateOrDeleteWithoutWhere).ToArray();
            if (withoutWhere.Length > 0)
            {
                string message =
                    $"Blocked: {withoutWhere.Length} UPDATE/DELETE statement(s) without a WHERE clause "
                    + $"on connection '{DisplayName(settings)}', where a WHERE clause is required for mutations.";
                return new(SqlSafetyDecisionKind.Blocked, message, classifications);
            }
        }

        if (settings.Mode == ConnectionSafetyMode.ReadOnly)
        {
            var offenders = statements
                .Where(static c => SqlStatementClassifier.SeverityOf(c.Class) > SqlStatementClassifier.SeverityOf(SqlStatementClass.Read))
                .ToArray();
            if (offenders.Length > 0)
            {
                string message =
                    $"Blocked: connection '{DisplayName(settings)}' is read-only, so statements above read "
                    + $"(found: {Summarize(offenders)}) cannot run. Change the connection safety mode to run them.";
                return new(SqlSafetyDecisionKind.Blocked, message, classifications);
            }

            return new(SqlSafetyDecisionKind.Allowed, string.Empty, classifications);
        }

        if (settings.Mode == ConnectionSafetyMode.Production)
        {
            var mutating = statements
                .Where(static c => SqlStatementClassifier.SeverityOf(c.Class) > SqlStatementClassifier.SeverityOf(SqlStatementClass.Read))
                .ToArray();
            if (mutating.Length > 0)
            {
                string message =
                    $"Connection '{DisplayName(settings)}' is marked as production. "
                    + $"{mutating.Length} mutating statement(s) ({Summarize(mutating)}) will run against it.";
                return new(SqlSafetyDecisionKind.ConfirmationRequired, message, classifications);
            }
        }

        return new(SqlSafetyDecisionKind.Allowed, string.Empty, classifications);
    }

    /// <summary>
    /// Server-side read-only session statements for engines whose driver
    /// declares <c>SupportsReadOnlySession</c>, or null when the engine has no
    /// well-defined session switch. The disable statement restores the session
    /// before a pooled connection is returned.
    /// </summary>
    public static (string EnableSql, string DisableSql)? GetReadOnlySessionSql(DatabaseTypeEnum databaseType)
        => databaseType switch
        {
            DatabaseTypeEnum.PostgreSql => (
                "SET default_transaction_read_only = on",
                "SET default_transaction_read_only = off"),
            DatabaseTypeEnum.Sqlite => (
                "PRAGMA query_only = ON",
                "PRAGMA query_only = OFF"),
            _ => null
        };

    /// <summary>
    /// Short badge text for the editor chip and document title, e.g.
    /// "PRODUCTION", "READ-ONLY", "PROD · READ-ONLY"; null when the connection
    /// carries neither a guard mode nor an environment tag.
    /// </summary>
    public static string? BuildBadgeText(ConnectionSafetyMode mode, ConnectionEnvironmentTag environmentTag)
    {
        string? modeBadge = mode switch
        {
            ConnectionSafetyMode.Production => "PRODUCTION",
            ConnectionSafetyMode.ReadOnly => "READ-ONLY",
            _ => null
        };

        if (environmentTag == ConnectionEnvironmentTag.Unspecified)
        {
            return modeBadge;
        }

        string envBadge = environmentTag.ToString().ToUpperInvariant();
        if (modeBadge is null)
        {
            return envBadge;
        }

        // "PROD" would just repeat the production mode badge.
        return mode == ConnectionSafetyMode.Production && environmentTag == ConnectionEnvironmentTag.Prod
            ? modeBadge
            : $"{envBadge} · {modeBadge}";
    }

    private static SqlStatementClassification[] ClassifySql(string? sql, SqlDialect dialect)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return [];
        }

        // Control directives are line-based. Strip them first so a directive
        // without a trailing semicolon does not swallow the following SQL into
        // one unknown (Admin) statement.
        string sanitized = StripControlCommandLines(sql);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return [];
        }

        var classifications = new List<SqlStatementClassification>();
        foreach (string statement in SqlDocumentViewModelHelper.ConvertSqlTextToListOfSqls(false, sanitized, dialect))
        {
            string trimmed = statement.Trim();
            if (trimmed.Length == 0 || IsControlOnly(trimmed))
            {
                continue;
            }

            Match export = SqlDocumentViewModelHelper.rxExportCsvXlsx.Match(trimmed);
            if (export.Success && export.Index == 0 && export.Length == trimmed.Length)
            {
                classifications.AddRange(ClassifySql(export.Groups["sql"].Value, dialect));
                continue;
            }

            SqlStatementClassification classification = SqlStatementClassifier.Classify(trimmed);
            if (!classification.IsEmpty)
            {
                classifications.Add(classification);
            }
        }

        return [.. classifications];
    }

    /// <summary>Removes whole lines that are JustyBase control directives.</summary>
    private static string StripControlCommandLines(string sql)
    {
        if (!sql.Contains('@', StringComparison.Ordinal)
            && sql.IndexOf("declare", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return sql;
        }

        var builder = new StringBuilder(sql.Length);
        foreach (string line in sql.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (IsControlOnly(line))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(line);
        }

        return builder.ToString();
    }

    private static bool IsControlOnly(string statement)
    {
        // A trailing semicolon is allowed on directives even though the
        // execution regexes stop at the value.
        string candidate = statement.Trim().TrimEnd(';', ' ', '\t');
        return IsWholeMatch(SqlDocumentViewModelHelper.SleepRegex, candidate)
           || IsWholeMatch(SqlDocumentViewModelHelper.ExtractRegex, candidate)
           || IsWholeMatch(SqlDocumentViewModelHelper.CompressRegex, candidate)
           || IsWholeMatch(SqlDocumentViewModelHelper.ChangeConnectionRegex, candidate)
           || IsWholeMatch(SqlDocumentViewModelHelper.RxSessionVariableDefine, candidate)
           || IsWholeMatch(SqlDocumentViewModelHelper.RxOracleDefine, candidate)
           || IsWholeMatch(SqlDocumentViewModelHelper.RxOracleServerOutput, candidate);
    }

    private static bool IsWholeMatch(Regex regex, string statement)
    {
        Match match = regex.Match(statement);
        return match.Success && match.Index == 0 && match.Length == statement.Length;
    }

    private static string DisplayName(ConnectionSafetySettings settings)
        => string.IsNullOrWhiteSpace(settings.ConnectionName) ? "(unknown connection)" : settings.ConnectionName;

    private static string Summarize(IReadOnlyList<SqlStatementClassification> statements)
    {
        var builder = new StringBuilder();
        foreach (var group in statements.GroupBy(static c => c.Class).OrderBy(static g => SqlStatementClassifier.SeverityOf(g.Key)))
        {
            if (builder.Length > 0)
            {
                builder.Append(", ");
            }

            builder.Append(group.Key).Append(" ×").Append(group.Count());
        }

        return builder.ToString();
    }
}
