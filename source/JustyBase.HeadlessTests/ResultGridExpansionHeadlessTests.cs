using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Controls.ResultGrid;
using JustyBase.Models;
using JustyBase.Services.ResultGrid;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Expand/collapse must stay cheap on big grouped results: it may only re-read the rows in the
/// viewport, never re-filter, re-sort or materialize the whole result again.
/// </summary>
public sealed class ResultGridExpansionHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task ExpandAll_DoesNotMaterializeEveryRow() => RunOnUi(() =>
    {
        const int rows = 200_000;
        const int groups = 200;
        TableOfSqlResults table = CreateTable(rows, groups);

        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.SetGroupColumns([1]);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(grid.IsGrouped);
        Assert.True(
            grid.MaterializedRowCount < 2_000,
            $"collapsed groups materialized {grid.MaterializedRowCount:N0} rows");

        grid.ExpandAll();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(rows + groups, grid.RenderedRowCount);
        Assert.True(
            grid.MaterializedRowCount < 2_000,
            $"expanded groups materialized {grid.MaterializedRowCount:N0} rows");

        grid.CollapseAll();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(groups, grid.RenderedRowCount);
        Assert.True(grid.MaterializedRowCount < 2_000);

        window.Close();
    });

    [Fact]
    public Task Collapse_ReusesTheTreeDataGridModel() => RunOnUi(() =>
    {
        TableOfSqlResults table = CreateTable(2_000, 20);

        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.SetGroupColumns([1]);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        TreeDataGrid view = grid.GetVisualDescendants().OfType<TreeDataGrid>()
            .First(item => item.Model is not null);
        object? model = view.Model;
        Assert.NotNull(model);

        grid.ExpandAll();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(model, view.Model);

        // Toggling one group header keeps the same sources and only moves the rows below it.
        int before = grid.RenderedRowCount;
        InvokeToggle(grid, FirstGroupPath(grid));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(model, view.Model);
        Assert.True(
            grid.RenderedRowCount < before,
            $"rows before={before}, after={grid.RenderedRowCount}");

        window.Close();
    });

    private static void InvokeToggle(ResultGridControl grid, string path)
    {
        System.Reflection.MethodInfo toggle = typeof(ResultGridControl).GetMethod(
            "ToggleGroupPath",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        _ = toggle.Invoke(grid, [path]);
    }

    private static string FirstGroupPath(ResultGridControl grid)
    {
        System.Reflection.FieldInfo field = typeof(ResultGridControl).GetField(
            "_grouping",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ResultGridVirtualGrouping grouping = (ResultGridVirtualGrouping)field.GetValue(grid)!;
        return grouping.GetAt(0) is VirtualGroupHeaderRow header ? header.Path : string.Empty;
    }

    private static TableOfSqlResults CreateTable(int rowCount, int groupCount)
    {
        var table = new TableOfSqlResults();
        table.Headers.AddRange(["ID", "REGION", "AMOUNT"]);
        table.TypeCodes = [TypeCode.Int32, TypeCode.String, TypeCode.Decimal];
        for (int i = 0; i < rowCount; i++)
        {
            table.Rows.Add(new TableRow
            {
                Fields = [i, $"REGION {i % groupCount:000}", (decimal)i],
            });
        }

        table.FilteredRows.AddRange(table.Rows);
        return table;
    }
}
