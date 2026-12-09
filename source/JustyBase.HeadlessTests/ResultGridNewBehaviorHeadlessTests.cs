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
using JustyBase.Services.ResultGrid;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>Covers the latest result-grid UX fixes: frozen group headers, chip reorder,
/// go-to-column and selection statistics.</summary>
public sealed class ResultGridNewBehaviorHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task GroupingPanel_HiddenUntilGroupingOrHeaderDrag() => RunOnUi(() =>
    {
        SqlResultsView view = SqlResultsFindFlowHeadlessTests.CreateView(out var vm);
        using var lease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        vm.GridVisible = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var panel = view.FindControl<Border>("GroupingPanelBorder")!;
        var grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        Assert.False(panel.IsVisible, "GROUP BY bar should not occupy space when unused");

        // Starting an upward header drag reveals the drop target; a horizontal drag over
        // the headers must not reveal it (that gesture reorders columns).
        TreeDataGridColumnHeader header = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(item => item.ColumnIndex == 0);
        TextBlock grip = header.GetVisualDescendants().OfType<TextBlock>()
            .First(block => block.Classes.Contains("headerDrag"));
        Point start = grip.TranslatePoint(new Point(4, 7), window)!.Value;
        Point drag = start + new Point(0, -40);
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(drag, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsVisible, "GROUP BY bar should appear while dragging a header upward");

        // Move back into the grid before releasing so this drag is not a grouping drop.
        Point cancel = start + new Point(0, 80);
        window.MouseMove(cancel, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.MouseUp(cancel, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsVisible, "GROUP BY bar should hide when the drag ends without grouping");

        // An active grouping keeps it visible.
        vm.GroupedColumns.Add("A");
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsVisible);

        vm.GroupedColumns.Clear();
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsVisible);
        window.Close();
    });

    [Fact]
    public Task Grouping_FreezesGroupedColumnAndKeepsLabelVisible() => RunOnUi(() =>
    {
        var table = new TableOfSqlResults();
        table.Headers.AddRange(["NAME", "REGION", "STATUS", "AMOUNT"]);
        table.TypeCodes = [TypeCode.String, TypeCode.String, TypeCode.String, TypeCode.Decimal];
        for (int i = 0; i < 60; i++)
        {
            table.Rows.Add(new TableRow { Fields = [$"Name{i}", "EMEA", $"S{i % 3}", (decimal)i] });
        }

        table.FilteredRows.AddRange(table.Rows);

        var grid = new ResultGridControl();
        var window = new Window { Width = 700, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(table);
        grid.SetGroupColumns([2]);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // The grouped column was moved into the frozen block by grouping itself.
        Assert.True(grid.IsPinned(2));
        Assert.Contains(2, grid.PinnedColumns);

        TextBlock label = grid.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Text?.StartsWith("STATUS = ", StringComparison.Ordinal) == true);
        double before = label.TranslatePoint(default, grid)!.Value.X;
        Assert.InRange(before, 0, 60);

        TreeDataGrid dataGrid = grid.GetVisualDescendants().OfType<TreeDataGrid>()
            .First(view => view.IsVisible && view.Bounds.Width > 200);
        ScrollViewer? scroll = dataGrid.GetVisualDescendants().OfType<ScrollViewer>()
            .OrderByDescending(static viewer => viewer.Bounds.Height)
            .FirstOrDefault();
        Assert.NotNull(scroll);
        scroll.Offset = new Vector(300, 0);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        double after = label.TranslatePoint(default, grid)!.Value.X;
        Assert.Equal(before, after, 1);

        grid.ClearGrouping();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(grid.PinnedColumns);

        window.Close();
    });

    [Fact]
    public Task GroupingPanel_DraggingChipChangesGroupOrder() => RunOnUi(() =>
    {
        SqlResultsView view = SqlResultsFindFlowHeadlessTests.CreateView(out var vm);
        using var lease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        vm.GridVisible = true;
        vm.GroupedColumns.Add("A");
        vm.GroupedColumns.Add("B");
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        List<Border> chips = view.GetVisualDescendants()
            .OfType<Border>()
            .Where(border => border.Name == "GroupChip")
            .ToList();
        Assert.Equal(2, chips.Count);

        Point start = Center(chips[0], window);
        Point end = Center(chips[1], window);
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["B", "A"], vm.GroupedColumns);
        ResultGridControl grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        Assert.Equal(["B", "A"], grid.GroupColumnHeaders);
        Assert.True(grid.IsPinned(1));
        Assert.False(grid.IsPinned(0));
        window.Close();
    });

    [Fact]
    public Task GoToColumn_EnterBringsRequestedColumnIntoView() => RunOnUi(() =>
    {
        SqlResultsView view = SqlResultsFindFlowHeadlessTests.CreateView(out var vm);
        using var lease = vm;
        for (int i = 2; i < 14; i++)
        {
            vm.CurrentResultsTable.Headers.Add($"COL{i:00}");
        }

        vm.CurrentResultsTable.Rows.Clear();
        vm.CurrentResultsTable.FilteredRows.Clear();
        for (int i = 0; i < 40; i++)
        {
            object[] fields = new object[14];
            fields[0] = $"Name{i}";
            fields[1] = i;
            for (int column = 2; column < fields.Length; column++)
            {
                fields[column] = column + i;
            }

            var row = new TableRow { Fields = fields };
            vm.CurrentResultsTable.Rows.Add(row);
            vm.CurrentResultsTable.FilteredRows.Add(row);
        }

        // Re-push the table so the view rebuilds its column model with the new headers.
        view.CurrentResultsTable = null!;
        view.CurrentResultsTable = vm.CurrentResultsTable;

        var window = new Window { Width = 700, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        vm.GridVisible = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // The left column panel replaced the "go to column" autocomplete box.
        vm.IsColumnSidebarVisible = true;
        vm.ColumnSidebarFilter = "COL12";
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("COL12", Assert.Single(vm.ColumnSidebarItems).Name);

        Button columnButton = view.GetVisualDescendants().OfType<Button>()
            .First(button => Equals(button.Content, "COL12"));
        columnButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        ResultGridControl grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        List<TreeDataGridColumnHeader> headers = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .ToList();
        Assert.True(
            headers.Any(item => item.ColumnIndex == 12),
            "headers=" + string.Join(",", headers.Select(item => item.ColumnIndex)) +
            " columns=" + grid.Columns.Count);
        TreeDataGridColumnHeader header = headers.First(item => item.ColumnIndex == 12);
        Rect bounds = header.TranslatePoint(default, grid) is { } origin
            ? new Rect(origin, header.Bounds.Size)
            : default;
        // The header must at least be realized and intersect the (now narrower, because
        // the column sidebar is open) grid viewport.
        Assert.True(bounds.X < grid.Bounds.Width && bounds.Right > 0, $"header bounds: {bounds}, grid: {grid.Bounds}");

        window.Close();
    });

    [Fact]
    public Task Stats_NumericAndMixedDisplayStrings() => RunOnUi(() =>
    {
        var calculator = new CellStatsCalculator();
        CellStatsResult numeric = calculator.Calculate([(10m, TypeCode.Decimal), (20m, TypeCode.Decimal)]);
        Assert.True(numeric.IsNumericSelection);
        Assert.Contains("Sum", numeric.ToDisplayString(), StringComparison.Ordinal);
        Assert.Contains("Min", numeric.ToDisplayString(), StringComparison.Ordinal);
        Assert.Contains("Max", numeric.ToDisplayString(), StringComparison.Ordinal);

        CellStatsResult mixed = calculator.Calculate([(10m, TypeCode.Decimal), ("text", TypeCode.String)]);
        Assert.False(mixed.IsNumericSelection);
        Assert.Contains("Count", mixed.ToDisplayString(), StringComparison.Ordinal);
        Assert.Contains("Distinct", mixed.ToDisplayString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Sum", mixed.ToDisplayString(), StringComparison.Ordinal);
    });

    [Fact]
    public Task GroupLabel_DoubleTapExpandsAndCollapses() => RunOnUi(() =>
    {
        var table = new TableOfSqlResults();
        table.Headers.AddRange(["NAME", "AMOUNT"]);
        table.TypeCodes = [TypeCode.String, TypeCode.Decimal];
        for (int i = 0; i < 20; i++)
        {
            table.Rows.Add(new TableRow { Fields = [$"Name{i % 2}", (decimal)i] });
        }

        table.FilteredRows.AddRange(table.Rows);

        var grid = new ResultGridControl();
        var window = new Window { Width = 800, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(table);
        grid.SetGroupColumns([0]);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        // New groups start collapsed: only the two group headers are materialized.
        int collapsedRows = grid.RenderedRowCount;
        Assert.Equal(2, collapsedRows);

        DoubleTapGroupLabel(grid);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(grid.RenderedRowCount > collapsedRows, "double tap did not expand the group");

        DoubleTapGroupLabel(grid);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(collapsedRows, grid.RenderedRowCount);

        window.Close();
    });

    private static void DoubleTapGroupLabel(ResultGridControl grid)
    {
        TextBlock label = grid.GetVisualDescendants().OfType<TextBlock>()
            .First(block => block.Text?.StartsWith("NAME = ", StringComparison.Ordinal) == true);
        label.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, null!));
    }

    private static Point Center(Border chip, Window window) =>
        chip.TranslatePoint(
            new Point(chip.Bounds.Width / 2, chip.Bounds.Height / 2),
            window)!.Value;
}
