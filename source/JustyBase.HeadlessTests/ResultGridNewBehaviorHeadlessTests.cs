using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Controls.ResultGrid;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Models;
using JustyBase.Services.ResultGrid;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>Covers the result-grid gestures the owner-drawn host took over: drag-to-group,
/// chip reorder, go-to-column and group expansion.</summary>
public sealed class ResultGridNewBehaviorHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task HeaderDragUpward_GroupsTheColumn() => RunOnUi(() =>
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
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Point start = grid.TranslatePoint(
            new Point(cell.GutterWidth + (cell.ColumnWidth(0) / 2), cell.GroupingAreaHeight + 12),
            window)!.Value;
        Point drop = grid.TranslatePoint(
            new Point(cell.GutterWidth + (cell.ColumnWidth(0) / 2), 2),
            window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(drop, RawInputModifiers.LeftMouseButton);
        window.MouseUp(drop, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.True(grid.IsGrouped);
        Assert.Equal([0], grid.GroupColumns);
        Assert.Equal(["NAME"], grid.GroupColumnHeaders);

        window.Close();
    });

    [Fact]
    public Task Grouping_LabelsTheGroupInTheFirstColumn() => RunOnUi(() =>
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

        // The group label belongs to the first display column, not to the grouped column.
        var cell = Assert.IsType<CellGrid>(grid.Content);
        Assert.StartsWith("STATUS = ", cell.TextAt(0, 0), StringComparison.Ordinal);
        Assert.Equal(["STATUS"], grid.GroupColumnHeaders);
        Assert.Equal(3, grid.RenderedRowCount);

        window.Close();
    });

    [Fact]
    public Task GroupingPanel_DraggingChipChangesGroupOrder() => RunOnUi(() =>
    {
        var table = new TableOfSqlResults();
        table.Headers.AddRange(["A", "B", "C"]);
        table.TypeCodes = [TypeCode.String, TypeCode.String, TypeCode.String];
        for (int i = 0; i < 20; i++)
        {
            table.Rows.Add(new TableRow { Fields = [$"a{i % 2}", $"b{i % 3}", $"c{i}"] });
        }

        table.FilteredRows.AddRange(table.Rows);

        var grid = new ResultGridControl();
        var window = new Window { Width = 700, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(table);
        grid.SetGroupColumns([0, 1]);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Rect first = cell.GroupChipBounds(0);
        Rect second = cell.GroupChipBounds(1);

        Point start = grid.TranslatePoint(
            new Point(first.X + (first.Width / 2), first.Y + (first.Height / 2)), window)!.Value;
        Point end = grid.TranslatePoint(
            new Point(second.Right - 4, second.Y + (second.Height / 2)), window)!.Value;
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([1, 0], grid.GroupColumns);
        Assert.Equal(["B", "A"], grid.GroupColumnHeaders);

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
        var cell = Assert.IsType<CellGrid>(grid.Content);
        Assert.Equal(12, cell.TableColumnAt(cell.DisplayPositionOf(12)));
        Assert.True(
            cell.ScrollOffset.X > 0,
            "the requested column was not scrolled into view");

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
    public Task GroupLabel_ClickExpandsAndCollapses() => RunOnUi(() =>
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

        // New groups start collapsed: only the two group headers are shown.
        int collapsedRows = grid.RenderedRowCount;
        Assert.Equal(2, collapsedRows);

        ClickGroupLabel(grid, window);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(grid.RenderedRowCount > collapsedRows, "click did not expand the group");

        ClickGroupLabel(grid, window);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(collapsedRows, grid.RenderedRowCount);

        window.Close();
    });

    private static void ClickGroupLabel(ResultGridControl grid, Window window)
    {
        var cell = Assert.IsType<CellGrid>(grid.Content);
        Point row = grid.TranslatePoint(
            new Point(cell.GutterWidth + 10, cell.GroupingAreaHeight + 24 + 11),
            window)!.Value;
        window.MouseDown(row, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(row, MouseButton.Left, RawInputModifiers.LeftMouseButton);
    }
}
