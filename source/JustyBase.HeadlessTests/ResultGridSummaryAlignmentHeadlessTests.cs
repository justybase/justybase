using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Controls.ResultGrid;
using JustyBase.Models;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The summary strip is a separate horizontal viewport below the grid. It must follow the
/// body scroll offset and the realised column widths, otherwise the aggregates drift away
/// from the columns they describe.
/// </summary>
public sealed class ResultGridSummaryAlignmentHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task Summary_TracksHorizontalScroll() => RunOnUi(() =>
    {
        var table = new TableOfSqlResults();
        string[] headers = ["NAME", "C1", "C2", "C3", "C4", "C5", "C6", "AMOUNT"];
        table.Headers.AddRange(headers);
        table.TypeCodes = [.. headers.Select((_, i) => i == headers.Length - 1 ? TypeCode.Decimal : TypeCode.String)];
        for (int i = 0; i < 100; i++)
        {
            table.Rows.Add(new TableRow { Fields = [$"Name{i}", "a", "b", "c", "d", "e", "f", (decimal)i] });
        }

        table.FilteredRows.AddRange(table.Rows);

        var grid = new ResultGridControl();
        var window = new Window { Width = 700, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(table);

        var setAggregate = typeof(ResultGridControl).GetMethod(
            "SetAggregate",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        _ = setAggregate.Invoke(grid, [headers.Length - 1, ColumnSummaryType.Sum, true]);

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        ScrollViewer? body = grid.GetVisualDescendants().OfType<ScrollViewer>()
            .FirstOrDefault(viewer => viewer.Bounds.Height > 40);
        Assert.NotNull(body);
        body.Offset = new Vector(300, 0);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        List<TreeDataGridCell> cells = grid.GetVisualDescendants().OfType<TreeDataGridCell>()
            .Where(static cell => cell.RowIndex == 0 && cell.ColumnIndex >= 0)
            .OrderBy(static cell => cell.ColumnIndex)
            .ToList();
        List<Border> summaryCells = grid.GetVisualDescendants().OfType<Border>()
            .Where(static border => border.Classes.Contains("summaryCell"))
            .ToList();

        Assert.NotEmpty(cells);
        Assert.Equal(headers.Length, summaryCells.Count);

        foreach (TreeDataGridCell cell in cells)
        {
            double cellX = cell.TranslatePoint(default, grid)!.Value.X;
            double summaryX = summaryCells[cell.ColumnIndex].TranslatePoint(default, grid)!.Value.X;
            Assert.True(
                Math.Abs(cellX - summaryX) < 2,
                $"column {cell.ColumnIndex}: cell x={cellX}, summary x={summaryX}");
        }

        window.Close();
    });

    [Fact]
    public Task Summary_TracksPinnedAndScrollableColumns() => RunOnUi(() =>
    {
        var table = new TableOfSqlResults();
        string[] headers = ["NAME", "REGION", "STATUS", "C1", "C2", "AMOUNT"];
        table.Headers.AddRange(headers);
        table.TypeCodes = [.. headers.Select((_, i) => i == headers.Length - 1 ? TypeCode.Decimal : TypeCode.String)];
        for (int i = 0; i < 100; i++)
        {
            table.Rows.Add(new TableRow
            {
                Fields = [$"Name{i}", "EMEA", "PAID", "c1", "c2", (decimal)i],
            });
        }

        table.FilteredRows.AddRange(table.Rows);

        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(table);
        grid.TogglePin(0);
        grid.TogglePin(2);

        var setAggregate = typeof(ResultGridControl).GetMethod(
            "SetAggregate",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        _ = setAggregate.Invoke(grid, [headers.Length - 1, ColumnSummaryType.Sum, true]);
        _ = setAggregate.Invoke(grid, [headers.Length - 1, ColumnSummaryType.Count, true]);

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        List<(double X, double Width)> headerCells = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .Where(static header => header.ColumnIndex >= 0)
            .Select(header => (
                header.TranslatePoint(default, grid)!.Value.X,
                header.Bounds.Width))
            .OrderBy(static item => item.Item1)
            .ToList();

        List<(double X, double Width)> summaryCells = grid.GetVisualDescendants()
            .OfType<Border>()
            .Where(static border => border.Classes.Contains("summaryCell"))
            .Select(border => (
                border.TranslatePoint(default, grid)!.Value.X,
                border.Bounds.Width))
            .OrderBy(static item => item.Item1)
            .ToList();

        Assert.Equal(headers.Length, summaryCells.Count);
        Assert.NotEmpty(headerCells);
        foreach ((double x, double width) in headerCells)
        {
            Assert.True(
                summaryCells.Any(cell => Math.Abs(cell.X - x) < 2 && Math.Abs(cell.Width - width) < 2),
                $"no summary cell at x={x:0.0} w={width:0.0}; " +
                "summary: " + string.Join("; ", summaryCells.Select(static item => $"{item.X:0.0}/{item.Width:0.0}")));
        }

        // Pinned columns are rendered in the left grid and must still be aligned with their summaries.
        Assert.Equal(2, grid.PinnedColumns.Count);

        window.Close();
    });
}
