using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Input;
using JustyBase.Controls.ResultGrid;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The result grid context menu borrows the useful, self-contained actions from the
/// VS Code result grid: cell/column copy, row formats, sort, filter and hide.
/// </summary>
public sealed class ResultGridContextMenuHeadlessTests : HeadlessSessionTestBase
{
    private static readonly string[] NewMenuHeaders =
    [
        "Copy cell value",
        "Copy column name",
        "TSV values",
        "Markdown table",
        "JSON object",
        "SQL INSERT",
        "Sort ascending",
        "Sort descending",
        "Filter by this value",
        "Clear filter for this column",
        "Hide this column",
    ];

    [Fact]
    public Task ContextMenu_ExposesThePortedActions() => RunOnUi(() =>
    {
        SqlResultsView view = SqlResultsFindFlowHeadlessTests.CreateView(out var vm);
        using var lease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        ContextMenu menu = view.FindControl<ResultGridControl>("ResultGrid")!.ContextMenu!;
        var headers = new HashSet<string>();
        CollectHeaders(menu, headers);
        foreach (string header in NewMenuHeaders)
        {
            Assert.Contains(header, headers);
        }

        Assert.Contains("Copy row as", headers);
        window.Close();
    });

    [Fact]
    public Task RowAndCellFormats_MatchTheVsCodeGrid() => RunOnUi(() =>
    {
        SqlResultsView view = SqlResultsFindFlowHeadlessTests.CreateView(out var vm);
        using var lease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        Assert.Equal("Name0", grid.BuildCellText(0, 0));
        Assert.Equal("0", grid.BuildCellText(0, 1));

        Assert.Equal("Name0\t0", grid.BuildRowText(0, ResultGridRowCopyFormat.Tsv));
        Assert.Equal("| A | B |\n| --- | --- |\n| Name0 | 0 |",
            grid.BuildRowText(0, ResultGridRowCopyFormat.Markdown));
        Assert.Equal("{\n  \"A\": \"Name0\",\n  \"B\": 0\n}",
            grid.BuildRowText(0, ResultGridRowCopyFormat.Json));
        Assert.Equal("INSERT INTO <table> (\"A\", \"B\") VALUES ('Name0', 0);",
            grid.BuildRowText(0, ResultGridRowCopyFormat.SqlInsert));

        // A quote in the text is escaped for both JSON and SQL output.
        vm.CurrentResultsTable.Rows[0].Fields[0] = "O'\"Neil";
        Assert.Contains("O'\\\"Neil", grid.BuildRowText(0, ResultGridRowCopyFormat.Json));
        Assert.Contains("'O''\"Neil'", grid.BuildRowText(0, ResultGridRowCopyFormat.SqlInsert));

        window.Close();
    });

    [Fact]
    public Task FilterAndHideMenuItems_ActOnTheRightClickedColumn() => RunOnUi(() =>
    {
        SqlResultsView view = SqlResultsFindFlowHeadlessTests.CreateView(out var vm);
        using var lease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        vm.GridVisible = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        SetContextCell(grid, window, 0, 1);
        Assert.Equal(0, grid.ContextRowIndex);
        Assert.Equal(1, grid.ContextColumnIndex);

        grid.FilterByValue(1, grid.BuildCellText(0, 1));
        Assert.Contains("filter B: 0", grid.BuildStatusText(), StringComparison.Ordinal);
        grid.ClearColumnFilterFor(1);
        Assert.Contains("cleared filter B", grid.BuildStatusText(), StringComparison.Ordinal);

        // Clicking the menu item hides the right-clicked column and updates the panel.
        Assert.True(grid.IsColumnVisible(1));
        ClickMenuItem(view, "Hide this column");
        Assert.False(grid.IsColumnVisible(1));
        Assert.Equal(2, vm.ColumnSidebarItems.Count);
        Assert.False(vm.ColumnSidebarItems[1].IsVisible);
        window.Close();
    });

    private static void CollectHeaders(ItemsControl menu, HashSet<string> headers)
    {
        foreach (object? item in menu.Items)
        {
            if (item is not MenuItem menuItem)
            {
                continue;
            }

            if (menuItem.Header is string header)
            {
                headers.Add(header);
            }

            CollectHeaders(menuItem, headers);
        }
    }

    private static void ClickMenuItem(SqlResultsView view, string header)
    {
        MenuItem? item = FindMenuItem(view.FindControl<ResultGridControl>("ResultGrid")!.ContextMenu!, header);
        Assert.NotNull(item);
        item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static MenuItem? FindMenuItem(ItemsControl menu, string header)
    {
        foreach (object? entry in menu.Items)
        {
            if (entry is not MenuItem menuItem)
            {
                continue;
            }

            if (Equals(menuItem.Header, header))
            {
                return menuItem;
            }

            if (FindMenuItem(menuItem, header) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static void SetContextCell(ResultGridControl grid, Window window, int row, int column)
    {
        var cell = Assert.IsType<CellGrid>(grid.Content);
        double x = cell.GutterWidth;
        for (int previous = 0; previous < column; previous++)
        {
            x += cell.ColumnWidth(previous);
        }

        x += cell.ColumnWidth(column) / 2;
        double y = cell.GroupingAreaHeight + 24 + (row * 23) + 11.5;
        Point at = grid.TranslatePoint(new Point(x, y), window)!.Value;

        window.MouseDown(at, MouseButton.Right, RawInputModifiers.None);
        window.MouseUp(at, MouseButton.Right, RawInputModifiers.RightMouseButton);
        Dispatcher.UIThread.RunJobs();
    }
}
