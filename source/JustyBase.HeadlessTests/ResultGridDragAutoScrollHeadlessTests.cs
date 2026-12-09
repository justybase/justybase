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
/// Holding a selection drag against the viewport edge auto-scrolls the owner-drawn grid
/// in the drag direction and keeps extending the selection over the revealed cells.
/// </summary>
public sealed class ResultGridDragAutoScrollHeadlessTests : HeadlessSessionTestBase
{
    private const double RowHeight = 23;
    private const double HeaderHeight = 24;

    [Fact]
    public Task DragToBottomEdge_AutoScrollsAndExtendsSelection() => RunOnUiAsync(async () =>
    {
        var grid = new ResultGridControl();
        var window = new Window { Width = 600, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(CreateTable(rows: 200, columns: 3));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Point start = CellCenter(grid, window, rowIndex: 0, columnIndex: 0);
        Point bottomEdge = grid.TranslatePoint(
            new Point(grid.Bounds.Width / 2, grid.Bounds.Height - 2), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(bottomEdge, RawInputModifiers.LeftMouseButton);

        // Hold the pointer against the bottom edge: the grid must keep scrolling.
        await Task.Delay(600);
        window.MouseUp(bottomEdge, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.True(grid.GetVerticalOffset() > 100,
            $"expected vertical auto-scroll, offset={grid.GetVerticalOffset()}");
        int maxSelectedRow = grid.GetSelectedCells().Max(static cell => cell.Row);
        Assert.True(maxSelectedRow > 10,
            $"selection should extend past the initially visible rows, maxRow={maxSelectedRow}");

        window.Close();
    });

    [Fact]
    public Task DragToRightEdge_AutoScrollsAndExtendsSelection() => RunOnUiAsync(async () =>
    {
        var grid = new ResultGridControl();
        var window = new Window { Width = 600, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(CreateTable(rows: 5, columns: 12));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Point start = CellCenter(grid, window, rowIndex: 0, columnIndex: 0);
        Point gridOrigin = grid.TranslatePoint(new Point(0, 0), window)!.Value;
        Point rightEdge = new Point(gridOrigin.X + grid.Bounds.Width - 2, start.Y);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(rightEdge, RawInputModifiers.LeftMouseButton);

        await Task.Delay(600);
        window.MouseUp(rightEdge, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Assert.True(cell.ScrollOffset.X > 100,
            $"expected horizontal auto-scroll, offset={cell.ScrollOffset.X}");
        int maxSelectedColumn = grid.GetSelectedCells().Max(static cell => cell.Column);
        Assert.True(maxSelectedColumn > 2,
            $"selection should extend past the initially visible columns, maxColumn={maxSelectedColumn}");

        window.Close();
    });

    [Fact]
    public Task DragAutoScroll_WhenTheGridCollapses_DoesNotThrow() => RunOnUiAsync(async () =>
    {
        var grid = new ResultGridControl();
        var window = new Window { Width = 600, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(CreateTable(rows: 50, columns: 3));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Point start = CellCenter(grid, window, rowIndex: 0, columnIndex: 0);
        Point bottomEdge = grid.TranslatePoint(
            new Point(grid.Bounds.Width / 2, grid.Bounds.Height - 2), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(bottomEdge, RawInputModifiers.LeftMouseButton);

        // The results pane can collapse while the drag-scroll timer keeps running.
        grid.Height = 1;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(100);

        window.MouseUp(bottomEdge, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Assert.True(grid.GetVerticalOffset() >= 0);

        window.Close();
    });

    private static Point CellCenter(ResultGridControl grid, Window window, int rowIndex, int columnIndex)
    {
        var cell = Assert.IsType<CellGrid>(grid.Content);
        double x = cell.GutterWidth;
        for (int previous = 0; previous < columnIndex; previous++)
        {
            x += cell.ColumnWidth(previous);
        }

        x += cell.ColumnWidth(columnIndex) / 2;
        double y = cell.GroupingAreaHeight + HeaderHeight + (rowIndex * RowHeight) + (RowHeight / 2);
        return grid.TranslatePoint(new Point(x, y), window)!.Value;
    }

    private static TableOfSqlResults CreateTable(int rows, int columns)
    {
        var table = new TableOfSqlResults();
        for (int c = 0; c < columns; c++)
        {
            table.Headers.Add($"COL{c}");
            table.TypeCodes.Add(TypeCode.Int32);
        }

        for (int r = 0; r < rows; r++)
        {
            object?[] fields = new object?[columns];
            for (int c = 0; c < columns; c++)
            {
                fields[c] = r * 100 + c;
            }

            table.Rows.Add(new TableRow { Fields = fields });
        }

        table.FilteredRows.AddRange(table.Rows);
        return table;
    }
}
