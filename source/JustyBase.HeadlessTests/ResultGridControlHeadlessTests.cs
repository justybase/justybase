using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Controls.ResultGrid;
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
    public Task Grouping_HeaderExpander_TogglesGroup() => RunOnUi(() =>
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

        ToggleButton expander = grid.GetVisualDescendants()
            .OfType<ToggleButton>()
            .First(button => button.Name == "GroupExpander");
        expander.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(29, grid.RenderedRowCount);

        window.Close();
    });

    [Fact]
    public Task TogglePin_SplitsFrozenAndScrollableGrids() => RunOnUi(() =>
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

        List<TreeDataGrid> views = grid.GetVisualDescendants().OfType<TreeDataGrid>().ToList();
        Assert.Equal(2, views.Count);
        Assert.Contains(views, static view => view.IsVisible && view.Bounds.Width > 0);
        Assert.Contains(views, static view => view.IsVisible && view.Bounds.Width > 300);

        grid.TogglePin(1);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.False(grid.IsPinned(1));
        Assert.Empty(grid.PinnedColumns);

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
        System.Reflection.MethodInfo setAggregate = typeof(ResultGridControl).GetMethod(
            "SetAggregate",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        _ = setAggregate.Invoke(grid, [2, ColumnSummaryType.Sum, true]);
        _ = setAggregate.Invoke(grid, [2, ColumnSummaryType.Count, true]);

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        List<Border> summaryCells = grid.GetVisualDescendants().OfType<Border>()
            .Where(static border => border.Classes.Contains("summaryCell"))
            .ToList();
        Assert.Equal(3, summaryCells.Count);

        var stack = Assert.IsType<StackPanel>(summaryCells[2].Child);
        Assert.Equal(2, stack.Children.Count);
        Assert.True(summaryCells[2].Height > 27);

        window.Close();
    });

    [Fact]
    public Task HeaderDrag_RaisesColumnDroppedEvent() => RunOnUi(() =>
    {
        var table = CreateTable();
        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 500, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        ResultGridColumnDroppedEventArgs? dropped = null;
        grid.ColumnHeaderDropped += (_, e) => dropped = e;

        TreeDataGridColumnHeader header = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(item => item.ColumnIndex == 0);
        TextBlock grip = header.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerDrag"));
        Point start = grip.TranslatePoint(
            new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2),
            window)!.Value;
        Point end = start - new Point(0, 10);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(dropped);
        Assert.Equal(0, dropped!.ColumnIndex);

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

        List<TreeDataGridColumnHeader> headers = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .Where(static header => header.ColumnIndex >= 0)
            .OrderBy(static header => header.ColumnIndex)
            .ToList();
        TextBlock grip = headers[1].GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerDrag"));
        Point start = grip.TranslatePoint(
            new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2),
            window)!.Value;
        Point end = headers[0].TranslatePoint(
            new Point(headers[0].Bounds.Width / 2, headers[0].Bounds.Height / 2),
            window)!.Value;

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

        TreeDataGridColumnHeader header = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(item => item.ColumnIndex == 0);
        TextBlock grip = header.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerDrag"));
        Point start = grip.TranslatePoint(
            new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2),
            window)!.Value;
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

        List<TreeDataGrid> views = grid.GetVisualDescendants().OfType<TreeDataGrid>().ToList();
        List<ScrollViewer> scrolls = views
            .Select(view => view.GetVisualDescendants().OfType<ScrollViewer>()
                .OrderByDescending(static viewer => viewer.Bounds.Height)
                .First())
            .ToList();
        Assert.Equal(2, scrolls.Count);

        scrolls[1].Offset = new Vector(0, 60);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(60, scrolls[1].Offset.Y, 1);
        Assert.Equal(60, scrolls[0].Offset.Y, 1);

        scrolls[0].Offset = new Vector(0, 30);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(30, scrolls[1].Offset.Y, 1);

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

        TreeDataGridColumnHeader header = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(item => item.ColumnIndex == 1);
        TextBlock label = header.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerLabel"));
        Point center = label.TranslatePoint(
            new Point(label.Bounds.Width / 2, label.Bounds.Height / 2),
            window)!.Value;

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

        TreeDataGridColumnHeader header = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(item => item.ColumnIndex == 1);
        TextBlock label = header.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerLabel"));
        Point center = label.TranslatePoint(
            new Point(label.Bounds.Width / 2, label.Bounds.Height / 2),
            window)!.Value;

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
        TreeDataGridColumnHeader second = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(header => header.ColumnIndex == 1);
        TextBlock grip = second.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerDrag"));
        Point start = grip.TranslatePoint(
            new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2),
            window)!.Value;
        Point end = start + new Point(40, 120);

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        TreeDataGridColumnHeader third = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(header => header.ColumnIndex == 2);
        TextBlock thirdLabel = third.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerLabel"));
        Point center = thirdLabel.TranslatePoint(
            new Point(thirdLabel.Bounds.Width / 2, thirdLabel.Bounds.Height / 2),
            window)!.Value;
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

