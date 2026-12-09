using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using JustyBase.Controls.ResultGrid;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Models;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Aggregates are drawn by the owner-drawn grid itself, so the summary stays attached to its
/// columns while the body scrolls or columns are pinned.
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
        grid.SetAggregate(headers.Length - 1, ColumnSummaryType.Sum, true);

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Assert.Equal(1, cell.SummaryLineCount);

        cell.ScrollTo(new Vector(300, 0));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        IReadOnlyList<string> lines = grid.SummaryLines(headers.Length - 1);
        Assert.Single(lines);
        Assert.False(string.IsNullOrWhiteSpace(lines[0]), "the amount summary disappeared after scrolling");
        Assert.Equal(1, cell.SummaryLineCount);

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
        grid.SetAggregate(headers.Length - 1, ColumnSummaryType.Sum, true);
        grid.SetAggregate(headers.Length - 1, ColumnSummaryType.Count, true);

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var cell = Assert.IsType<CellGrid>(grid.Content);
        Assert.Equal(2, grid.PinnedColumns.Count);
        Assert.Equal(2, cell.FrozenColumnCount);
        Assert.Equal(2, cell.SummaryLineCount);
        Assert.Equal(2, grid.SummaryLines(headers.Length - 1).Count);
        Assert.Equal(cell.FrozenWidth, cell.ColumnWidth(0) + cell.ColumnWidth(2), 1);

        window.Close();
    });
}
