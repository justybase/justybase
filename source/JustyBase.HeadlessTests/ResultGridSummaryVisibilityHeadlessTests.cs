using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Controls.ResultGrid;
using JustyBase.Models;
using AvaloniaGrid = Avalonia.Controls.Grid;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The summary strip must not reserve space until an aggregate is selected, and the frozen
/// split must track the realized width of pinned columns after the user resizes them.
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

        Assert.Equal(0, grid.ActiveAggregateCount);
        Assert.False(VisibleSummaryCells(grid).Any());

        SetAggregate(grid, 1, ColumnSummaryType.Sum, true);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, grid.ActiveAggregateCount);
        Assert.True(VisibleSummaryCells(grid).Any());

        // Regression: the summary strip must sit below the grid, not cover it. Replacing
        // RowDefinitions with a new one-row collection previously left Grid.Row=1 arranged
        // in row 0, hiding the whole table behind the aggregate value.
        TreeDataGrid body = grid.GetVisualDescendants().OfType<TreeDataGrid>()
            .First(static view => view.IsVisible && view.Bounds.Width > 300);
        Border strip = grid.GetVisualDescendants().OfType<Border>()
            .First(static border => border.Classes.Contains("summaryStrip") && border.IsVisible);
        Assert.True(body.Bounds.Height > 200, $"grid collapsed to {body.Bounds.Height}");
        Assert.True(strip.Bounds.Y >= body.Bounds.Bottom - 1, $"strip overlaps grid: {strip.Bounds} vs {body.Bounds}");
        Assert.Equal(27, strip.Bounds.Height, 1);

        SetAggregate(grid, 1, ColumnSummaryType.Sum, false);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, grid.ActiveAggregateCount);
        Assert.False(VisibleSummaryCells(grid).Any());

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

        AvaloniaGrid layout = grid.GetVisualDescendants().OfType<AvaloniaGrid>()
            .First(static item => item.ColumnDefinitions.Count == 2);
        TreeDataGrid frozen = grid.GetVisualDescendants().OfType<TreeDataGrid>()
            .First(static view => view.IsVisible && view.Bounds.Width < 400 && view.Columns is { Count: > 0 });
        Assert.True(layout.ColumnDefinitions[0].ActualWidth > 0);

        var frozenColumns = frozen.Columns!;
        double originalWidth = frozenColumns[0].ActualWidth;

        Thumb resizer = frozen.GetVisualDescendants().OfType<Thumb>()
            .First(static thumb => thumb.Name == "PART_Resizer");
        Point start = resizer.TranslatePoint(
            new Point(resizer.Bounds.Width / 2, resizer.Bounds.Height / 2),
            window)!.Value;
        Point end = start - new Point(100, 0);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(
            frozenColumns[0].ActualWidth < originalWidth - 40,
            $"resizer did not shrink the column: {originalWidth} -> {frozenColumns[0].ActualWidth}");
        Assert.Equal(frozenColumns[0].ActualWidth, layout.ColumnDefinitions[0].ActualWidth, 1);

        window.Close();
    });

    private static IEnumerable<Border> VisibleSummaryCells(ResultGridControl grid) =>
        grid.GetVisualDescendants().OfType<Border>()
            .Where(static border => border.Classes.Contains("summaryCell") && border.IsVisible);

    private static void SetAggregate(
        ResultGridControl grid,
        int column,
        ColumnSummaryType aggregate,
        bool enabled)
    {
        var method = typeof(ResultGridControl).GetMethod(
            "SetAggregate",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        _ = method.Invoke(grid, [column, aggregate, enabled]);
    }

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
