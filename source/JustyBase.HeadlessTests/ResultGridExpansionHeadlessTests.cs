using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using JustyBase.Controls.ResultGrid;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Models;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Group expansion in the owner-drawn grid is a view-state change: it must not force a new
/// sort or lose the column layout, and expanding every group still costs only the flattened list.
/// </summary>
public sealed class ResultGridExpansionHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task ExpandAll_ShowsEveryRow() => RunOnUi(() =>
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
        Assert.Equal(groups, grid.RenderedRowCount);

        grid.ExpandAll();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(rows + groups, grid.RenderedRowCount);

        grid.CollapseAll();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(groups, grid.RenderedRowCount);

        window.Close();
    });

    [Fact]
    public Task Collapse_KeepsSortAndColumnWidths() => RunOnUi(() =>
    {
        TableOfSqlResults table = CreateTable(2_000, 20);

        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.SetGroupColumns([1]);
        grid.SortBy(2, descending: true);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var cell = Assert.IsType<CellGrid>(grid.Content);
        double amountWidth = cell.ColumnWidth(2);
        grid.ExpandAll();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        int before = grid.RenderedRowCount;
        Assert.Equal(2, grid.SortColumnIndex);
        Assert.True(grid.SortDescending);

        Point groupRow = grid.TranslatePoint(
            new Point(cell.GutterWidth + 10, cell.GroupingAreaHeight + 24 + 11),
            window)!.Value;
        window.MouseDown(groupRow, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(groupRow, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(
            grid.RenderedRowCount < before,
            $"rows before={before}, after={grid.RenderedRowCount}");
        Assert.Equal(2, grid.SortColumnIndex);
        Assert.Equal(amountWidth, cell.ColumnWidth(2), 1);

        window.Close();
    });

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
