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
/// The summary must not reserve a strip until an aggregate is selected, and the frozen split
/// must keep matching the width of the pinned columns after the user resizes them.
/// </summary>
public sealed class ResultGridSummaryVisibilityHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task SummaryStrip_AppearsOnlyWhenAggregatesExist() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 700, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Assert.Equal(0, grid.ActiveAggregateCount);
        Assert.Equal(0, cell.SummaryLineCount);

        grid.SetAggregate(1, ColumnSummaryType.Sum, true);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, grid.ActiveAggregateCount);
        Assert.Equal(1, cell.SummaryLineCount);
        Assert.Single(grid.SummaryLines(1));

        grid.SetAggregate(1, ColumnSummaryType.Sum, false);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, grid.ActiveAggregateCount);
        Assert.Equal(0, cell.SummaryLineCount);

        window.Close();
    });

    [Fact]
    public Task FrozenSplit_MatchesRealizedWidthAfterResize() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(table);
        grid.TogglePin(0);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var cell = Assert.IsType<CellGrid>(grid.Content);
        double originalWidth = cell.ColumnWidth(0);
        Assert.Equal(originalWidth, cell.FrozenWidth, 1);

        Point start = grid.TranslatePoint(
            new Point(cell.GutterWidth + originalWidth - 1, cell.GroupingAreaHeight + 12),
            window)!.Value;
        Point end = start - new Point(100, 0);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(
            cell.ColumnWidth(0) < originalWidth - 40,
            $"resizer did not shrink the column: {originalWidth} -> {cell.ColumnWidth(0)}");
        Assert.Equal(cell.ColumnWidth(0), cell.FrozenWidth, 1);

        window.Close();
    });

    private static TableOfSqlResults CreateTable()
    {
        var table = new TableOfSqlResults();
        string[] headers = ["NAME", "AMOUNT"];
        table.Headers.AddRange(headers);
        table.TypeCodes = [TypeCode.String, TypeCode.Decimal];
        for (int i = 0; i < 40; i++)
        {
            table.Rows.Add(new TableRow { Fields = [$"Name{i}", (decimal)i] });
        }

        table.FilteredRows.AddRange(table.Rows);
        return table;
    }
}
