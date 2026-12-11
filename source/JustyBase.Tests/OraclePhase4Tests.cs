using System.Text.RegularExpressions;
using JustyBase.PluginCommon.Models;
using OraclePlugin;
using OracleService = OraclePlugin.Oracle;

namespace JustyBase.Tests;

/// <summary>
/// Phase 4 plugin-level checks: explain script shape, maintenance templates
/// and the ORTA tuning advisor over DBMS_XPLAN pipe-format text. Live
/// behavior is covered in JustyBase.IntegrationTests (Category=OracleLive).
/// </summary>
public sealed class OraclePhase4Tests
{
    private static OracleService CreateService()
        => new(new DbConnectionOptions(Username: "scott", Password: "tiger", Ip: "dbhost", Port: "1521", Database: "ORCLPDB1"));

    [Fact]
    public void GetExplainCode_UsesOneStatementIdAcrossExplainAndReadback()
    {
        string sql = CreateService().GetExplainCode("ORCLPDB1", "HR", "EMPLOYEES");

        var ids = Regex.Matches(sql, @"'(JB[A-Z0-9]+)'").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Single(ids);
        Assert.Contains("EXPLAIN PLAN SET STATEMENT_ID", sql, StringComparison.Ordinal);
        Assert.Contains("DBMS_XPLAN.DISPLAY", sql, StringComparison.Ordinal);
        Assert.Contains("HR.EMPLOYEES", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void GetGenerateStats_UsesDbmsStatsWithEscapedLiterals()
    {
        string sql = CreateService().GetGenerateStats("db", "O'RLY", "EMP'X");

        Assert.Contains("DBMS_STATS.GATHER_TABLE_STATS", sql, StringComparison.Ordinal);
        Assert.Contains("ownname => 'O''RLY'", sql, StringComparison.Ordinal);
        Assert.Contains("tabname => 'EMP''X'", sql, StringComparison.Ordinal);
        Assert.Contains("cascade => TRUE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void GetGroom_MovesTableAndRebuildsIndexes()
    {
        string sql = CreateService().GetGroom("db", "HR", "EMPLOYEES");

        Assert.Contains("ALTER TABLE HR.EMPLOYEES MOVE;", sql, StringComparison.Ordinal);
        Assert.Contains("REBUILD", sql, StringComparison.Ordinal);
        Assert.Contains("ALL_INDEXES", sql, StringComparison.Ordinal);
    }

    private const string FullScanPlan = """
        | Id  | Operation                     | Name          | Rows  | Bytes | Cost (%CPU)| Time     |
        |----:| --------------------------- | ------------- | -----:| ------:| -----------:|----------|
        |   0 | SELECT STATEMENT              |               |   100K |  3900K | 12345 (54) | 00:00:03 |
        |   1 |  TABLE ACCESS FULL            | EMPLOYEES     |   100K |  3900K | 12345 (54) | 00:00:03 |
        """;

    private const string AnalyzePlan = """
        | Id  | Operation | Name | Rows | Bytes | Cost (%CPU) | Time | A-Rows | A-Time (ms) |
        |----:|-----------|------|-----:|------:|-------------|------|-------:|------------:|
        | 0 | SELECT STATEMENT |  | 100K | 3900K | 300 (100) | 00:00:01 | 107 | 0.4 |
        | 1 | TABLE ACCESS FULL | EMPLOYEES | 100K | 3900K | 300 (100) | 00:00:01 | 107 | 0.4 |
        """;

    [Fact]
    public void TuningAdvisor_FlagsSelectStarFullScanAndHighCost()
    {
        var hints = OracleTuningAdvisor.AnalyzePlanText(FullScanPlan, "SELECT * FROM employees WHERE id = 1");

        Assert.Contains(hints, h => h.Id == "ORTA-001");
        Assert.Contains(hints, h => h.Id == "ORTA-002" && h.Severity == "warning");
        Assert.Contains(hints, h => h.Id == "ORTA-004");
    }

    [Fact]
    public void TuningAdvisor_FlagsRowMisestimateFromActuals()
    {
        var hints = OracleTuningAdvisor.AnalyzePlanText(AnalyzePlan, "SELECT id FROM employees");

        Assert.Contains(hints, h => h.Id == "ORTA-006");
        Assert.DoesNotContain(hints, h => h.Id == "ORTA-001");
    }

    [Fact]
    public void TuningAdvisor_FlagsCartesianAndNestedLoops()
    {
        const string plan = """
            | Id  | Operation                     | Name | Rows  | Bytes | Cost (%CPU)| Time     |
            |----:| --------------------------- | ---- | -----:| ------:| -----------:|----------|
            |   0 | SELECT STATEMENT              |      |  200M |    10G |  9999 (50) | 00:10:00 |
            |   1 |  MERGE JOIN CARTESIAN         |      |  200M |    10G |  9999 (50) | 00:10:00 |
            |   2 |   NESTED LOOPS                |      | 100K |   3900K |     9 (10) | 00:00:01 |
            """;

        var hints = OracleTuningAdvisor.AnalyzePlanText(plan, sql: null);

        Assert.Contains(hints, h => h.Id == "ORTA-005" && h.Severity == "critical");
        Assert.Contains(hints, h => h.Id == "ORTA-003");
    }

    [Fact]
    public void TuningAdvisor_EmptyPlanReturnsOnlySqlHints()
    {
        var hints = OracleTuningAdvisor.AnalyzePlanText(planText: null, sql: "SELECT * FROM t");

        Assert.Single(hints);
        Assert.Equal("ORTA-001", hints[0].Id);
    }

    [Fact]
    public void PrepareSingleStatement_RejectsNonDml()
    {
        Assert.Throws<ArgumentException>(() => CreateService().ExplainPlanText("BEGIN NULL; END;"));
    }
}
