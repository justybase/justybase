using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Threading;
using JustyBase.Controls.ResultGrid;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Models;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Header and group-row presentation in the owner-drawn grid: group labels live in the first
/// display column and the column filter flyout stays compact.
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

        var cell = Assert.IsType<CellGrid>(grid.Content);
        string label = cell.TextAt(0, 0);
        Assert.StartsWith("UNITSCOUT = ", label, StringComparison.Ordinal);

        window.Close();
    });

    [Fact]
    public Task ColumnFlyout_UsesCompactPanel() => RunOnUi(() =>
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

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Flyout flyout = Assert.IsType<Flyout>(cell.OpenColumnFilter(0));
        var panel = Assert.IsType<Border>(flyout.Content);

        Assert.True(panel.Width <= 380, $"flyout panel is {panel.Width:0}px wide");
        Assert.True(panel.MaxHeight <= 640, $"flyout panel is {panel.MaxHeight:0}px tall");

        host.Close();
    });
}
