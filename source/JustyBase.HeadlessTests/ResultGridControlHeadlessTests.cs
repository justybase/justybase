using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Controls.ResultGrid;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Models;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Headless coverage for the TreeDataGrid result host: data binding, grouping,
/// text search, find navigation and sorting.
/// </summary>
public sealed class ResultGridControlHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task SetTable_ShowsAllRowsAndColumns() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(100, grid.VisibleRowCount);
        Assert.Equal(3, grid.Columns.Count);
        Assert.False(grid.IsGrouped);

        window.Close();
    });

    [Fact]
    public Task Grouping_CreatesHeadersAndExpandCollapseWorks() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.SetGroupColumns([1]);
        grid.CollapseAll();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(grid.IsGrouped);
        Assert.Equal(["STATUS"], grid.GroupColumnHeaders);
        Assert.Equal(4, grid.RenderedRowCount); // PAID, CANCELLED, SHIPPED, HOLD headers

        grid.ExpandAll();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(104, grid.RenderedRowCount);

        window.Close();
    });

    [Fact]
    public Task Grouping_GroupRowClick_TogglesGroup() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.CollapseAll();
        grid.SetGroupColumns([1]);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(4, grid.RenderedRowCount);

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Point groupRow = grid.TranslatePoint(
            new Point(cell.GutterWidth + 10, cell.GroupingAreaHeight + 24 + 11),
            window)!.Value;
        window.MouseDown(groupRow, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(groupRow, MouseButton.Left, RawInputModifiers.LeftMouseButton);

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(29, grid.RenderedRowCount);

        window.Close();
    });

    [Fact]
    public Task TogglePin_FreezesTheColumnWidth() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.TogglePin(1);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(grid.IsPinned(1));
        Assert.Equal([1], grid.PinnedColumns);

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Assert.Equal(1, cell.FrozenColumnCount);
        Assert.Equal(cell.ColumnWidth(1), cell.FrozenWidth, 1);

        grid.TogglePin(1);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.False(grid.IsPinned(1));
        Assert.Empty(grid.PinnedColumns);
        Assert.Equal(0, cell.FrozenColumnCount);

        window.Close();
    });

    [Fact]
    public Task Summary_StacksMultipleAggregates() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.SetAggregate(2, ColumnSummaryType.Sum, true);
        grid.SetAggregate(2, ColumnSummaryType.Count, true);

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, grid.ActiveAggregateCount);
        IReadOnlyList<string> lines = grid.SummaryLines(2);
        Assert.Equal(2, lines.Count);
        Assert.StartsWith("Σ ", lines[0], StringComparison.Ordinal);
        Assert.Contains("4", lines[0], StringComparison.Ordinal);
        Assert.Contains("100", lines[1], StringComparison.Ordinal);
        Assert.Equal(2, Assert.IsType<CellGrid>(grid.Content).SummaryLineCount);

        window.Close();
    });

    [Fact]
    public Task HeaderDrag_UpwardGroupsColumn() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Point start = HeaderCenter(grid, window, 1);
        Point end = grid.TranslatePoint(new Point(HeaderCenterX(grid, 1), 2), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.True(grid.IsGrouped);
        Assert.Equal([1], grid.GroupColumns);

        window.Close();
    });

    [Fact]
    public Task HeaderDrag_ReordersColumns() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Point start = HeaderCenter(grid, window, 1);
        Point end = HeaderCenter(grid, window, 0);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([1, 0, 2], grid.ColumnOrder);

        window.Close();
    });

    [Fact]
    public Task HeaderDrag_ShowsDragGhost() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.False(grid.IsDragGhostVisible);

        Point start = HeaderCenter(grid, window, 0);
        Point first = start + new Point(24, 40);
        Point second = first + new Point(60, -18);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(first, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.True(grid.IsDragGhostVisible);
        Assert.Equal("NAME", grid.DragGhostText);
        Assert.True(grid.DragGhostUsesAnchoredPlacement);
        Rect firstRect = grid.DragGhostRect;

        // A second move must slide the label with the cursor; PlacementMode.Pointer would
        // freeze it at the first position in Avalonia 12.
        window.MouseMove(second, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(second.X - first.X, grid.DragGhostRect.X - firstRect.X, 1);
        Assert.Equal(second.Y - first.Y, grid.DragGhostRect.Y - firstRect.Y, 1);

        window.MouseUp(second, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Assert.False(grid.IsDragGhostVisible);

        window.Close();
    });

    [Fact]
    public Task PinnedGrid_VerticalScrollStaysInSync() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.TogglePin(0);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        grid.SetVerticalOffset(60);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(60, grid.GetVerticalOffset(), 1);
        var cell = Assert.IsType<CellGrid>(grid.Content);
        Assert.Equal(60, cell.ScrollOffset.Y, 1);
        Assert.Equal(1, cell.FrozenColumnCount);

        window.Close();
    });

    [Fact]
    public Task HeaderDoubleClick_InsertsColumnNameWithoutSorting() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        string? inserted = null;
        grid.ColumnHeaderDoubleTapped += (_, header) => inserted = header;

        Point center = HeaderCenter(grid, window, 1);

        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, grid.SortColumnIndex);

        // The second press of the double click reaches the header with ClickCount=2 and must
        // insert the name instead of flipping the sort direction.
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("STATUS", inserted);
        Assert.Equal(1, grid.SortColumnIndex);
        Assert.False(grid.SortDescending);

        window.Close();
    });

    [Fact]
    public Task HeaderClick_SortsColumn() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Point center = HeaderCenter(grid, window, 1);

        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, grid.SortColumnIndex);

        window.Close();
    });

    [Fact]
    public Task HeaderDrag_DoesNotSwallowNextHeaderClick() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // Drop the second header far away from every header, like a missed grouping drop.
        Point start = HeaderCenter(grid, window, 1);
        Point end = start + new Point(40, 120);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Point center = HeaderCenter(grid, window, 2);
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, grid.SortColumnIndex);

        window.Close();
    });

    [Fact]
    public Task ApplySearch_FiltersVisibleRows() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.ApplySearch("Name42", contains: true);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, grid.VisibleRowCount);
        Assert.Equal("Name42", grid.GetRowAt(0)!.Fields[0]);

        grid.ApplySearch("", contains: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(100, grid.VisibleRowCount);

        window.Close();
    });

    [Fact]
    public Task Find_NavigatesMatches() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.Find("Name42", forward: true);
        Assert.Equal(1, grid.FindMatchCount);

        grid.ClearFind();
        Assert.Equal(0, grid.FindMatchCount);

        window.Close();
    });

    [Fact]
    public Task SortBy_ReordersRows() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        grid.SortBy(2, descending: false);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, grid.SortColumnIndex);
        Assert.False(grid.SortDescending);
        Assert.Equal(0m, grid.GetRowAt(0)!.Fields[2]);

        grid.SortBy(2, descending: true);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(grid.SortDescending);
        Assert.Equal(99m, grid.GetRowAt(0)!.Fields[2]);

        window.Close();
    });

    private static double HeaderCenterX(ResultGridControl grid, int column)
    {
        var cell = Assert.IsType<CellGrid>(grid.Content);
        double x = cell.GutterWidth;
        int position = cell.DisplayPositionOf(column);
        for (int previous = 0; previous < position; previous++)
        {
            x += cell.ColumnWidth(cell.TableColumnAt(previous));
        }

        return x + (cell.ColumnWidth(column) / 2);
    }

    private static Point HeaderCenter(ResultGridControl grid, Window window, int column)
    {
        var cell = Assert.IsType<CellGrid>(grid.Content);
        return grid.TranslatePoint(
            new Point(HeaderCenterX(grid, column), cell.GroupingAreaHeight + 12),
            window)!.Value;
    }

    private static TableOfSqlResults CreateTable()
    {
        var table = new TableOfSqlResults();
        table.Headers.AddRange(["NAME", "STATUS", "AMOUNT"]);
        table.TypeCodes = [TypeCode.String, TypeCode.String, TypeCode.Decimal];

        string[] statuses = ["PAID", "CANCELLED", "SHIPPED", "HOLD"];
        for (int i = 0; i < 100; i++)
        {
            table.Rows.Add(new TableRow { Fields = [$"Name{i}", statuses[i % statuses.Length], (decimal)i] });
        }

        table.FilteredRows.AddRange(table.Rows);
        return table;
    }

}

