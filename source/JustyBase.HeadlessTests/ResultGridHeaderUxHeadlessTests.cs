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
/// Header and group-row presentation: group labels belong at the grid's left edge and the
/// column flyout stays compact.
/// </summary>
public sealed class ResultGridHeaderUxHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task GroupLabel_IsAnchoredAtTheLeftEdge() => RunOnUi(() =>
    {
        var table = new TableOfSqlResults();
        table.Headers.AddRange(["MOVEMENTDATE", "AMOUNT", "UNITSCOUT"]);
        table.TypeCodes = [TypeCode.DateTime, TypeCode.Decimal, TypeCode.Int32];
        for (int i = 0; i < 20; i++)
        {
            table.Rows.Add(new TableRow
            {
                Fields = [new DateTime(2024, 1, 1).AddDays(i), (decimal)i, i % 3],
            });
        }

        table.FilteredRows.AddRange(table.Rows);

        var grid = new ResultGridControl();
        var window = new Window { Width = 900, Height = 400, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        grid.SetTable(table);
        // Group by the last column: the label must not travel to that column.
        grid.SetGroupColumns([2]);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        TextBlock label = grid.GetVisualDescendants()
            .OfType<TextBlock>()
            .First(block => block.Text?.StartsWith("UNITSCOUT = ", StringComparison.Ordinal) == true);

        TreeDataGridColumnHeader firstHeader = grid.GetVisualDescendants()
            .OfType<TreeDataGridColumnHeader>()
            .First(header => header.ColumnIndex == 0);

        double labelX = label.TranslatePoint(default, grid)!.Value.X;
        double headerLeft = firstHeader.TranslatePoint(default, grid)!.Value.X;
        double headerRight = headerLeft + firstHeader.Bounds.Width;

        Assert.InRange(labelX, headerLeft, headerRight);

        window.Close();
    });

    [Fact]
    public Task ColumnFlyout_UsesCompactTabs() => RunOnUi(() =>
    {
        var table = new TableOfSqlResults();
        table.Headers.AddRange(["NAME", "AMOUNT"]);
        table.TypeCodes = [TypeCode.String, TypeCode.Decimal];
        table.Rows.Add(new TableRow { Fields = ["alpha", 1m] });
        table.FilteredRows.AddRange(table.Rows);

        var grid = new ResultGridControl();
        var host = new Window { Width = 900, Height = 400, Content = grid };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        grid.SetTable(table);
        host.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        System.Reflection.MethodInfo build = typeof(ResultGridControl).GetMethod(
            "BuildColumnFlyout",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var flyout = (Flyout)build.Invoke(grid, [0, false])!;
        var panel = (Border)flyout.Content!;

        var panelWindow = new Window { Width = 380, Height = 420, Content = panel };
        panelWindow.Show();
        panelWindow.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        List<Button> tabs = panelWindow.GetVisualDescendants()
            .OfType<Button>()
            .Where(button => button.Classes.Contains("filterTab"))
            .ToList();

        Assert.Equal(2, tabs.Count);
        foreach (Button tab in tabs)
        {
            Assert.True(
                tab.Bounds.Height <= 24,
                $"{tab.Content} tab is {tab.Bounds.Height:0.0}px tall");
        }

        panelWindow.Close();
        host.Close();
    });
}
