using System.ComponentModel;
using JustyBase.Models;
using JustyBase.Services.ResultGrid;

namespace JustyBase.Tests;

/// <summary>
/// Covers <see cref="ResultGridGroupPlanBuilder"/>: the plan is what lets the grid group a large
/// result without one group object per row, so its window and group boundaries are the contract
/// the view relies on.
/// </summary>
public sealed class ResultGridGroupPlanTests
{
    [Fact]
    public void Build_WithoutGrouping_KeepsRowOrderAndReportsNoGroups()
    {
        List<TableRow> rows = CreateRows(["A", "B"], [2, 1]);

        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [], -1, ListSortDirection.Ascending, groupLimit: 10, headerLimit: 10);

        Assert.False(plan.IsGrouped);
        Assert.False(plan.IsWindowed);
        Assert.Equal(0, plan.TotalGroupCount);
        Assert.Same(rows, plan.Rows);
        Assert.Same(rows, plan.ViewRows);
    }

    [Fact]
    public void Build_OrdersRowsByGroupKeyAndCountsEachGroup()
    {
        List<TableRow> rows = CreateRows(["B", "A", "B", "C"], [1, 2, 3, 4]);

        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 0);

        Assert.True(plan.IsGrouped);
        Assert.False(plan.IsWindowed);
        Assert.Equal(["A", "B", "C"], plan.GroupKeys.Cast<string>());
        Assert.Equal([1, 2, 1], plan.GroupCounts);
        Assert.Equal(["A", "B", "B", "C"], plan.Rows.Select(static row => (string)row.Fields[0]!));
        Assert.Equal(rows.Count, plan.VisibleRowCount);
    }

    [Fact]
    public void Build_KeepsRowsSortedByHeaderColumnInsideGroups()
    {
        List<TableRow> rows = CreateRows(["B", "A", "B", "A"], [1, 4, 3, 2]);

        // Sort by the second column; the plan must order by group key first, then by that sort.
        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0], sortColumn: 1, ListSortDirection.Descending, groupLimit: 0, headerLimit: 0);

        Assert.Equal(
            ["A:4", "A:2", "B:3", "B:1"],
            plan.Rows.Select(static row => $"{row.Fields[0]}:{row.Fields[1]}"));
    }

    [Fact]
    public void Build_SortingByGroupedColumnFlipsThatLevel()
    {
        List<TableRow> rows = CreateRows(["A", "B", "C"], [1, 2, 3]);

        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0], sortColumn: 0, ListSortDirection.Descending, groupLimit: 0, headerLimit: 0);

        Assert.Equal(["C", "B", "A"], plan.GroupKeys.Cast<string>());
    }

    [Fact]
    public void Build_WindowsWholeGroupsOnly()
    {
        List<TableRow> rows = CreateRows(["A", "A", "A", "B", "B", "C"], [1, 2, 3, 4, 5, 6]);

        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0], -1, ListSortDirection.Ascending, groupLimit: 2, headerLimit: 0);

        Assert.True(plan.IsWindowed);
        Assert.Equal(3, plan.TotalGroupCount);
        Assert.Equal(2, plan.VisibleGroupCount);
        Assert.Equal(5, plan.VisibleRowCount);
        Assert.Equal(["A", "A", "A", "B", "B"], plan.ViewRows.Select(static row => (string)row.Fields[0]!));
        // The whole result stays in Rows: windowing only limits what the grid materializes.
        Assert.Equal(6, plan.Rows.Count);
    }

    [Fact]
    public void Build_HeaderLimitDropsDeepestLevelButKeepsEveryTopLevelGroup()
    {
        // Two levels over two top-level groups: EU opens three headers (EU, PAID, HOLD) and US
        // opens two (US, PAID). A budget of four used to window the rows before US, which on a
        // real result hid every status after the first one. The nested level is dropped instead,
        // so both regions stay visible and only one level is materialized.
        List<TableRow> rows =
        [
            CreateRow("EU", "PAID", 1),
            CreateRow("EU", "HOLD", 2),
            CreateRow("US", "PAID", 3),
            CreateRow("US", "PAID", 4)
        ];

        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0, 1], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 4);

        Assert.False(plan.IsWindowed);
        Assert.True(plan.HasDroppedLevels);
        Assert.Equal([0], plan.GroupColumnIndices);
        Assert.Equal([0, 1], plan.RequestedGroupColumnIndices);
        Assert.Equal(2, plan.TotalGroupCount);
        Assert.Equal(2, plan.VisibleGroupCount);
        Assert.Equal(2, plan.VisibleHeaderCount);
        Assert.Equal(4, plan.VisibleRowCount);
        Assert.Equal(["EU", "EU", "US", "US"], plan.ViewRows.Select(static row => (string)row.Fields[0]!));
    }

    /// <summary>
    /// Grouping a status column and then a near-unique id used to show only the first status:
    /// that status alone consumed the header budget, so the row window closed before the next
    /// one. Every status must survive; the nested level is what gives way when the budget is hit.
    /// </summary>
    [Fact]
    public void Build_NestedHighCardinalityKeepsEveryTopLevelGroup()
    {
        var rows = new List<TableRow>();
        string[] statuses = ["CANCELLED", "HOLD", "NEW", "PAID", "SHIPPED"];
        for (int i = 0; i < 500; i++)
        {
            rows.Add(CreateRow(statuses[i % statuses.Length], i, i));
        }

        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0, 1], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 250);

        Assert.Equal(statuses.Order(StringComparer.Ordinal), plan.GroupKeys.Cast<string>());
        Assert.False(plan.IsWindowed);
        Assert.True(plan.HasDroppedLevels);
        Assert.Equal([0], plan.GroupColumnIndices);
        Assert.Equal(5, plan.VisibleHeaderCount);
        Assert.Equal(rows.Count, plan.VisibleRowCount);
    }

    [Fact]
    public void Build_HeaderLimitAboveNestedHeadersKeepsAllLevels()
    {
        var rows = new List<TableRow>();
        for (int i = 0; i < 50; i++)
        {
            rows.Add(CreateRow(i % 5, i, i));
        }

        // Five top-level groups plus fifty nested groups fit a hundred-header budget.
        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0, 1], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 100);

        Assert.False(plan.HasDroppedLevels);
        Assert.Equal([0, 1], plan.GroupColumnIndices);
        Assert.Equal(55, plan.VisibleHeaderCount);
    }

    [Fact]
    public void Build_WithoutLimitsReportsEveryGroupAndHeader()
    {
        List<TableRow> rows =
        [
            CreateRow("EU", "PAID", 1),
            CreateRow("EU", "HOLD", 2),
            CreateRow("US", "PAID", 3)
        ];

        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0, 1], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 0);

        Assert.False(plan.IsWindowed);
        Assert.Equal(2, plan.TotalGroupCount);
        Assert.Equal(2, plan.VisibleGroupCount);
        Assert.Equal(5, plan.VisibleHeaderCount);
        Assert.Equal(3, plan.VisibleRowCount);
    }

    [Fact]
    public void TryGetGroupRows_ReturnsTheGroupsRowRange()
    {
        List<TableRow> rows = CreateRows(["B", "A", "B", "C"], [1, 2, 3, 4]);
        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 0);

        Assert.True(plan.TryGetGroupRows("B", out IReadOnlyList<TableRow> rowsOfB));
        Assert.Equal(2, rowsOfB.Count);
        Assert.All(rowsOfB, static row => Assert.Equal("B", row.Fields[0]));

        Assert.False(plan.TryGetGroupRows("ZZ", out IReadOnlyList<TableRow> missing));
        Assert.Empty(missing);
    }

    [Fact]
    public void Build_NullAndDbNullKeysShareOneGroup()
    {
        List<TableRow> rows =
        [
            new TableRow { Fields = [null] },
            new TableRow { Fields = [DBNull.Value] },
            CreateRow("A")
        ];

        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 0);

        Assert.Equal(2, plan.TotalGroupCount);
        Assert.IsType<NullResultGridGroupKey>(plan.GroupKeys[0]);
        Assert.Equal(2, plan.GroupCounts[0]);
    }

    [Fact]
    public void Build_NullKeyIsAddressableInTheGroupLookup()
    {
        List<TableRow> rows = [new TableRow { Fields = [null] }, CreateRow("A")];
        ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
            rows, [0], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 0);

        Assert.True(plan.TryGetGroupRows(NullResultGridGroupKey.Instance, out IReadOnlyList<TableRow> nullRows));
        Assert.Single(nullRows);
        Assert.Null(nullRows[0].Fields[0]);
    }

    [Fact]
    public void Build_WithCancelledToken_Throws()
    {
        List<TableRow> rows = CreateRows(["A", "B"], [1, 2]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => ResultGridGroupPlanBuilder.Build(
            rows, [0], -1, ListSortDirection.Ascending, groupLimit: 0, headerLimit: 0, cts.Token));
    }

    private static List<TableRow> CreateRows(string[] keys, int[] values)
    {
        var rows = new List<TableRow>(keys.Length);
        for (int i = 0; i < keys.Length; i++)
        {
            rows.Add(CreateRow(keys[i], values[i]));
        }

        return rows;
    }

    private static TableRow CreateRow(object first, object? second = null, object? third = null)
    {
        object?[] fields = third is null ? [first, second] : [first, second, third];
        return new TableRow { Fields = fields };
    }
}
