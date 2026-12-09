using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Controls.ResultGrid;
using JustyBase.Models;
using System.Reflection;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Holding a selection drag against the viewport edge auto-scrolls the result grid
/// in the drag direction and keeps extending the selection over the revealed cells.
/// </summary>
public sealed class ResultGridDragAutoScrollHeadlessTests : HeadlessSessionTestBase
{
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

        int initiallyVisibleMaxRow = grid.GetVisualDescendants()
            .OfType<TreeDataGridCell>()
            .Max(static cell => cell.RowIndex);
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
        Assert.True(maxSelectedRow > initiallyVisibleMaxRow + 5,
            $"selection should extend past the initially visible rows ({initiallyVisibleMaxRow}), maxRow={maxSelectedRow}");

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

        int initiallyVisibleMaxColumn = grid.GetVisualDescendants()
            .OfType<TreeDataGridCell>()
            .Max(static cell => cell.ColumnIndex);
        Point start = CellCenter(grid, window, rowIndex: 0, columnIndex: 0);
        Point gridOrigin = grid.TranslatePoint(new Point(0, 0), window)!.Value;
        Point rightEdge = new Point(gridOrigin.X + grid.Bounds.Width - 2, start.Y);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(rightEdge, RawInputModifiers.LeftMouseButton);

        await Task.Delay(600);
        window.MouseUp(rightEdge, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        int maxSelectedColumn = grid.GetSelectedCells().Max(static cell => cell.Column);
        Assert.True(maxSelectedColumn > initiallyVisibleMaxColumn + 1,
            $"selection should extend past the initially visible columns ({initiallyVisibleMaxColumn}), maxColumn={maxSelectedColumn}");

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

        // The results pane can collapse (dock resize, hidden tool, cleared window) while the
        // drag-scroll timer keeps running; the viewport clamp then had min (header height)
        // greater than max (grid height) and threw from a dispatcher tick as an unobserved
        // task exception ("'24' cannot be greater than 0").
        grid.Height = 1;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        MethodInfo tick = typeof(ResultGridControl)
            .GetMethod("OnDragScrollTimerTick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Exception? failure = Record.Exception(() => tick.Invoke(grid, [null, EventArgs.Empty]));
        if (failure is TargetInvocationException invocation)
        {
            failure = invocation.InnerException;
        }

        window.MouseUp(bottomEdge, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        window.Close();

        Assert.Null(failure);
    });

    private static Point CellCenter(ResultGridControl grid, Window window, int rowIndex, int columnIndex)
    {
        TreeDataGridCell cell = grid.GetVisualDescendants()
            .OfType<TreeDataGridCell>()
            .First(item => item.RowIndex == rowIndex && item.ColumnIndex == columnIndex);
        return cell.TranslatePoint(
            new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), window)!.Value;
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
