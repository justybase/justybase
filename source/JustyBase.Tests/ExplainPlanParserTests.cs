using JustyBase.Services.Explain;

namespace JustyBase.Tests;

public sealed class ExplainPlanParserTests
{
    [Fact]
    public void Parse_PostgresArrows_BuildsNestedTreeWithSummary()
    {
        string[] lines =
        [
            "Seq Scan on orders  (cost=0.00..35.50 rows=2550 width=4)",
            "  ->  Hash Join  (cost=13.10..53.20 rows=2550 width=12)",
            "        ->  Seq Scan on customers  (cost=0.00..13.10 rows=100 width=8)",
            "        ->  Index Scan using orders_pk on orders  (cost=0.29..8.31 rows=100 width=4)",
            "              Index Cond: (id = 42)",
            "Planning Time: 0.412 ms",
            "Execution Time: 3.205 ms"
        ];

        var (roots, hasStructure, summary) = ExplainPlanParser.Parse(lines);

        Assert.True(hasStructure);
        var root = Assert.Single(roots);
        Assert.Equal("Seq Scan on orders", root.Name);
        Assert.Contains("rows=2550", root.Detail, StringComparison.Ordinal);

        var join = Assert.Single(root.Children);
        Assert.Equal("Hash Join", join.Name);
        Assert.Equal(2, join.Children.Count);
        Assert.Equal("Seq Scan on customers", join.Children[0].Name);

        var indexScan = join.Children[1];
        Assert.Equal("Index Scan using orders_pk on orders", indexScan.Name);
        Assert.Contains("Index Cond", indexScan.Detail, StringComparison.Ordinal);

        Assert.Equal(2, summary.Count);
        Assert.Contains("Planning Time", summary[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_IndentedPlanWithoutArrows_UsesIndentRanks()
    {
        string[] lines =
        [
            "Aggregate",
            "  Seq Scan on sales",
            "    Filter: amount &gt; 10",
            "  Hash on regions"
        ];

        var (roots, hasStructure, _) = ExplainPlanParser.Parse(lines);

        Assert.True(hasStructure);
        var root = Assert.Single(roots);
        Assert.Equal("Aggregate", root.Name);
        Assert.Equal(2, root.Children.Count);
        Assert.Contains("Filter:", root.Children[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_FlatLines_HasNoStructure()
    {
        var (roots, hasStructure, _) = ExplainPlanParser.Parse(["one", "two"]);

        Assert.False(hasStructure);
        Assert.Equal(2, roots.Count);
    }

    [Fact]
    public void Parse_OraclePipePlan_BuildsNestedTreeWithSummary()
    {
        string[] lines =
        [
            "Plan hash value: 1234567890",
            "| Id  | Operation                     | Name          | Rows  | Bytes | Cost (%CPU)| Time     |",
            "|----:| --------------------------- | ------------- | -----:| ------:| -----------:|----------|",
            "|   0 | SELECT STATEMENT              |               |     1 |   100 |     9 (15) | 00:00:01 |",
            "|   1 |  TABLE ACCESS BY INDEX ROWID  | EMPLOYEES     |     1 |   100 |     9 (15) | 00:00:01 |",
            "|   2 |   INDEX UNIQUE SCAN           | EMP_PK        |     1 |     0 |     1  (2) | 00:00:00 |",
            "Predicate Information (identified by operation id):",
            "   1 - access(\"EMPLOYEE_ID\":1=505)",
            "Note",
            "-----",
            "Tuning hint: [ORTA-001] Avoid SELECT * in Oracle production queries: Selecting all columns increases I/O."
        ];

        var (roots, hasStructure, summary) = ExplainPlanParser.Parse(lines);

        Assert.True(hasStructure);
        var root = Assert.Single(roots);
        Assert.Equal("SELECT STATEMENT", root.Name);
        var access = Assert.Single(root.Children);
        Assert.Equal("TABLE ACCESS BY INDEX ROWID", access.Name);
        Assert.Contains("EMPLOYEES", access.Detail, StringComparison.Ordinal);
        Assert.Contains("Rows=1", access.Detail, StringComparison.Ordinal);
        var index = Assert.Single(access.Children);
        Assert.Equal("INDEX UNIQUE SCAN", index.Name);
        Assert.Contains("EMP_PK", index.Detail, StringComparison.Ordinal);

        Assert.Contains(summary, l => l.StartsWith("Plan hash value", StringComparison.Ordinal));
        Assert.Contains(summary, l => l.StartsWith("Predicate Information", StringComparison.Ordinal));
        Assert.Contains(summary, l => l.Contains("access(", StringComparison.Ordinal));
        Assert.Contains(summary, l => l.StartsWith("Tuning hint:", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_OracleAnalyzePlan_SurfacesActualsInDetail()
    {
        string[] lines =
        [
            "| Id  | Operation | Name | Rows | Bytes | Cost (%CPU) | Time | A-Rows | A-Time (ms) |",
            "|----:|-----------|------|-----:|------:|-------------|------|-------:|------------:|",
            "| 0 | SELECT STATEMENT |  | 1 | 100 | 9 (15) | 00:00:01 | 1 | 0.42 |",
            "| 1 |  TABLE ACCESS FULL | EMPLOYEES | 100K | 3900K | 300 (100) | 00:00:01 | 107 | 0.4 |",
        ];

        var (roots, hasStructure, _) = ExplainPlanParser.Parse(lines);

        Assert.True(hasStructure);
        var root = Assert.Single(roots);
        Assert.Contains("A-Rows=1", root.Detail, StringComparison.Ordinal);
        var scan = Assert.Single(root.Children);
        Assert.Equal("TABLE ACCESS FULL", scan.Name);
        Assert.Contains("A-Rows=107", scan.Detail, StringComparison.Ordinal);
        Assert.Contains("A-Time=0.4", scan.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_Empty_ReturnsEmpty()
    {
        var (roots, hasStructure, summary) = ExplainPlanParser.Parse([]);

        Assert.False(hasStructure);
        Assert.Empty(roots);
        Assert.Empty(summary);
    }
}
