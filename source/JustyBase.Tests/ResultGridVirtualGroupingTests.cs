using JustyBase.Models;
using JustyBase.Services.DataGrid;

namespace JustyBase.Tests;

public sealed class ResultGridVirtualGroupingTests
{
    [Fact]
    public void CollapsedLayout_ReportsFullVirtualCountWithOnlyHeaders()
    {
        List<TableRow> rows = [Row("EU", "PAID"), Row("EU", "HOLD"), Row("US", "PAID")];

        var grouping = new ResultGridVirtualGrouping([0, 1]);
        grouping.SetRows(rows);

        Assert.Equal(3, grouping.LeafCount);
        Assert.Equal(5, grouping.GroupCount);
        Assert.Equal(2, grouping.TotalRows);
        Assert.Equal("EU", ((VirtualGroupHeaderRow)grouping.GetAt(0)!).Display);
        Assert.Equal(2, ((VirtualGroupHeaderRow)grouping.GetAt(0)!).Count);
        Assert.Equal("US", ((VirtualGroupHeaderRow)grouping.GetAt(1)!).Display);
        Assert.Null(grouping.GetAt(2));
    }

    [Fact]
    public void ExpandingAPath_ExposesOnlyItsRowsInTheVirtualSequence()
    {
        List<TableRow> rows = [Row("EU", "PAID"), Row("EU", "HOLD"), Row("US", "PAID")];

        var grouping = new ResultGridVirtualGrouping([0, 1]);
        grouping.SetRows(rows);

        grouping.Toggle("s:EU");

        // EU header, its two nested headers, then the collapsed US header.
        Assert.Equal(4, grouping.TotalRows);
        Assert.Equal("PAID", ((VirtualGroupHeaderRow)grouping.GetAt(1)!).Display);
        Assert.Equal("US", ((VirtualGroupHeaderRow)grouping.GetAt(3)!).Display);
    }

    [Fact]
    public void ExpandingLeafGroup_MakesEveryLeafReachableByVirtualIndex()
    {
        List<TableRow> rows = [Row("EU", "PAID"), Row("EU", "HOLD"), Row("US", "PAID")];

        var grouping = new ResultGridVirtualGrouping([0, 1]);
        grouping.SetRows(rows);
        grouping.Toggle("s:EU");
        grouping.Toggle("s:EU/s:PAID");

        Assert.Equal(5, grouping.TotalRows);
        Assert.Same(rows[0], grouping.GetAt(2));
        Assert.Same(rows[0], grouping.GetAt(IndexOf(grouping, rows[0])));
        Assert.Equal(-1, IndexOf(grouping, rows[1])); // collapsed HOLD subtree
        Assert.Equal(-1, IndexOf(grouping, rows[2])); // collapsed US subtree
    }

    [Fact]
    public void VirtualCountOfLargeLeafGroup_CoversAllLeavesWithoutMaterializingThem()
    {
        var rows = Enumerable.Range(0, 20_000).Select(_ => Row("A")).ToList();

        var grouping = new ResultGridVirtualGrouping([0]);
        grouping.SetRows(rows);

        Assert.Equal(1, grouping.TotalRows); // collapsed: just the header

        grouping.Toggle("s:A");
        Assert.Equal(20_001, grouping.TotalRows);
        Assert.Same(rows[19_999], grouping.GetAt(20_000));
        Assert.Equal(20_000, IndexOf(grouping, rows[19_999]));
    }

    [Fact]
    public void ReindexingAfterFilter_PreservesExpansion()
    {
        var grouping = new ResultGridVirtualGrouping([0]);
        grouping.SetRows([Row("A"), Row("A"), Row("B")]);
        grouping.Toggle("s:A");

        grouping.FilterTo(new HashSet<TableRow>([grouping.OrderedRows[0], grouping.OrderedRows[2]],
            ReferenceEqualityComparer.Instance));

        Assert.True(grouping.IsExpanded("s:A"));
        Assert.Equal(3, grouping.TotalRows); // A header, A leaf, B header
        Assert.Equal(1, ((VirtualGroupHeaderRow)grouping.GetAt(0)!).Count);
    }

    [Fact]
    public void ClearingFilter_RestoresAllRowsFromTheOriginalOrderedSnapshot()
    {
        var a1 = Row("A");
        var a2 = Row("A");
        var b = Row("B");
        var grouping = new ResultGridVirtualGrouping([0]);
        grouping.SetRows([a1, a2, b]);

        grouping.FilterTo(new HashSet<TableRow>([a1], ReferenceEqualityComparer.Instance));
        Assert.Equal(1, grouping.TotalRows); // one collapsed A header

        grouping.FilterTo(new HashSet<TableRow>([a1, a2, b], ReferenceEqualityComparer.Instance));
        Assert.Equal(2, grouping.TotalRows); // A and B headers
        Assert.Equal(2, ((VirtualGroupHeaderRow)grouping.GetAt(0)!).Count);
    }

    [Fact]
    public void GroupHeaderLabel_AppearsInGroupingColumnOnly()
    {
        var header = new VirtualGroupHeaderRow(
            "PAID", "PAID", 20_000, 0, 1, "s:PAID", false, ColumnName: "STATUS");

        string label = (string)ResultGridColumnFactory.GetCellValue(header, 1)!;
        Assert.Contains("STATUS = PAID", label, StringComparison.Ordinal);
        Assert.Contains("20", label, StringComparison.Ordinal);
        Assert.StartsWith("▸", label, StringComparison.Ordinal);
        Assert.Equal(string.Empty, ResultGridColumnFactory.GetCellValue(header, 0));
        Assert.Equal(string.Empty, ResultGridColumnFactory.GetCellValue(header, 2));

        var expanded = header with { IsExpanded = true };
        Assert.StartsWith("▾", (string)ResultGridColumnFactory.GetCellValue(expanded, 1)!, StringComparison.Ordinal);
    }

    [Fact]
    public void GroupHeaderLabel_UsesThousandsSeparator()
    {
        var header = new VirtualGroupHeaderRow(
            "PAID", "PAID", 25_000, 0, 0, "s:PAID", false, ColumnName: "STATUS");

        string label = (string)ResultGridColumnFactory.GetCellValue(header, 0)!;

        Assert.Equal($"▸ STATUS = PAID ({25_000.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)})", label);
    }

    [Fact]
    public void GroupHeader_ShowsConfiguredColumnAggregates()
    {
        var table = new TableOfSqlResults();
        table.Headers.Add("STATUS");
        table.Headers.Add("AMOUNT");
        table.TypeCodes = [TypeCode.String, TypeCode.Decimal];

        table.Rows.Add(Row("PAID", 10m));
        table.Rows.Add(Row("PAID", 32m));
        table.FilteredRows.AddRange(table.Rows);

        var grouping = new ResultGridVirtualGrouping([0]);
        grouping.SetColumnHeaders(table.Headers);
        grouping.SetSummaries(table, new Dictionary<int, ColumnSummaryType>
        {
            [1] = ColumnSummaryType.Sum
        });
        grouping.SetRows(table.Rows);

        var header = (VirtualGroupHeaderRow)grouping.GetAt(0)!;

        Assert.NotNull(header.Aggregates);
        Assert.True(header.Aggregates!.TryGetValue(1, out string? sum));
        Assert.StartsWith("Σ", sum, StringComparison.Ordinal);
        string amountCell = (string)ResultGridColumnFactory.GetCellValue(header, 1)!;
        Assert.Equal(sum, amountCell);
        // The grouping column keeps the label; an aggregated column shows the aggregate.
        string label = (string)ResultGridColumnFactory.GetCellValue(header, 0)!;
        Assert.Contains("STATUS = PAID", label, StringComparison.Ordinal);
    }

    [Fact]
    public void PathSegments_KeepDifferentTypesDistinct()
    {
        Assert.NotEqual(ResultGridVirtualGrouping.PathSegment(1), ResultGridVirtualGrouping.PathSegment("1"));
        Assert.Equal("null", ResultGridVirtualGrouping.PathSegment(DBNull.Value));
    }

    private static int IndexOf(ResultGridVirtualGrouping grouping, TableRow row) => grouping.IndexOf(row);

    private static TableRow Row(params object?[] fields) => new() { Fields = fields };
}
