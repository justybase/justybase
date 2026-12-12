using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.NetezzaSqlParser.Linter;

namespace JustyBase.Services;

/// <summary>
/// Host adapter that maps the shared risk policy
/// (<see cref="RiskLintRules"/>) into editor <see cref="LintIssue"/> diagnostics
/// with statement-level ranges. The driver-name string comes from
/// <see cref="SqlDialectResolver.DiagnosticSource"/> / DialectRuntime sources.
/// </summary>
public static class SqlRiskAnalysisService
{
    public static IReadOnlyList<LintIssue> Analyze(string sql, string? driverName = null)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return [];

        return RiskLintRules.Check(sql, DialectFromDriverName(driverName));
    }

    private static SqlDialect DialectFromDriverName(string? driverName) =>
        driverName?.ToLowerInvariant() switch
        {
            { } name when name.Contains("oracle") => SqlDialect.Oracle,
            { } name when name.Contains("db2") => SqlDialect.Db2,
            { } name when name.Contains("mssql") || name.Contains("sql server") => SqlDialect.Mssql,
            { } name when name.Contains("mysql") => SqlDialect.MySql,
            { } name when name.Contains("postgres") => SqlDialect.PostgreSql,
            { } name when name.Contains("access") => SqlDialect.Access,
            { } name when name.Contains("sqlite") => SqlDialect.Sqlite,
            _ => SqlDialect.Netezza,
        };
}
