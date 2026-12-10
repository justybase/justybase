using System.Text;
using JustyBase.Common.Contracts;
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
/// and an effective WHERE requirement rejects UPDATE/DELETE/MERGE without a
/// WHERE clause outright. The SQL text itself is never stored in messages —
/// only statement classes and counts.
/// </summary>
public static class SqlSafetyGate
{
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
                    $"Blocked: {withoutWhere.Length} UPDATE/DELETE/MERGE statement(s) without a WHERE clause "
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
