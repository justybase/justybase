using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.Common.Services;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Services;
using JustyBase.ViewModels.Documents;
using JustyBase.Views.Documents;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The history list is a <see cref="CellGrid"/> like the result panel, not a templated
/// <see cref="ListBox"/>: compact 23 px rows, its own header, resizable columns and the same
/// selection behavior. The toolbar and the detail editor above/below it stay compact.
/// </summary>
public sealed class HistoryViewHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task HistoryGrid_UsesCompactCellGrid() => RunOnUi(() =>
    {
        HistoryViewModel viewModel = CreateViewModel();
        var view = new HistoryView { DataContext = viewModel };
        var window = new Window { Width = 1000, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var grid = view.FindControl<CellGrid>("historyGrid");
        Assert.NotNull(grid);
        Assert.Empty(view.GetVisualDescendants().OfType<ListBox>());
        Assert.Equal(7, grid!.Table!.ColumnCount);
        Assert.Equal(2, grid.Table.RowCount);
        Assert.Equal(23, CellGrid.RowHeight);
        Assert.False(grid.ShowHeaderActions);
        Assert.False(grid.ShowTypeBadges);

        // The columns start compact instead of the type-based planned widths.
        Assert.InRange(grid.ColumnWidth(0), 30, 40);
        Assert.InRange(grid.ColumnWidth(1), 120, 150);
        Assert.InRange(grid.ColumnWidth(2), 70, 80);
        Assert.InRange(grid.ColumnWidth(3), 76, 90);
        Assert.InRange(grid.ColumnWidth(4), 100, 130);
        Assert.InRange(grid.ColumnWidth(5), 100, 130);
        Assert.True(grid.ColumnWidth(6) >= 300);

        window.Close();
    });

    [Fact]
    public Task HistoryGrid_SelectionDrivesTheDetailsPane() => RunOnUi(() =>
    {
        HistoryViewModel viewModel = CreateViewModel();
        var view = new HistoryView { DataContext = viewModel };
        var window = new Window { Width = 1000, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var grid = view.FindControl<CellGrid>("historyGrid");
        Assert.NotNull(grid);
        Assert.Same(viewModel.FilteredHistoryItems[0], viewModel.SelectedItem);

        Point secondRow = grid!.TranslatePoint(
            new Point(grid.GutterWidth + 10, 24 + CellGrid.RowHeight + 11),
            window)!.Value;
        window.MouseDown(secondRow, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(secondRow, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(viewModel.FilteredHistoryItems[1], viewModel.SelectedItem);
        Assert.Contains("select 2", viewModel.Doc.Text, StringComparison.OrdinalIgnoreCase);

        window.Close();
    });

    [Fact]
    public Task HistoryGrid_FilterRefreshRebuildsRowsAndKeepsWidths() => RunOnUi(() =>
    {
        HistoryViewModel viewModel = CreateViewModel();
        var view = new HistoryView { DataContext = viewModel };
        var window = new Window { Width = 1000, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var grid = view.FindControl<CellGrid>("historyGrid");
        Assert.NotNull(grid);
        double dateWidth = grid!.ColumnWidth(1);

        viewModel.FilteredHistoryItems.Add(new HistoryEntry
        {
            Date = new DateTime(2026, 8, 3, 10, 0, 0),
            Connection = "NZ_LOCAL",
            Database = "JUST_DATA",
            SQL = "select 3",
            Status = HistoryRunStatus.Success,
            DurationMs = 1500,
        });
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(3, grid.Table!.RowCount);
        Assert.Equal(dateWidth, grid.ColumnWidth(1));

        window.Close();
    });

    private static HistoryViewModel CreateViewModel()
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());
        var viewModel = new HistoryViewModel(
            new HistoryService(appData.Object),
            Mock.Of<IClipboardService>(),
            appData.Object,
            Mock.Of<IMessageForUserTools>(),
            Mock.Of<IDocumentCloseDecisionService>(),
            Mock.Of<IActiveDocumentManager>());

        // The service may have loaded the developer's real history; pin the rows used by the test.
        viewModel.FilteredHistoryItems.Clear();
        viewModel.FilteredHistoryItems.Add(new HistoryEntry
        {
            Date = new DateTime(2026, 8, 2, 13, 49, 21),
            Connection = "NZ_LOCAL",
            Database = "JUST_DATA",
            SQL = "select 1",
            Status = HistoryRunStatus.Unknown,
        });
        viewModel.FilteredHistoryItems.Add(new HistoryEntry
        {
            Date = new DateTime(2026, 8, 2, 13, 50, 20),
            Connection = "NZ_LOCAL",
            Database = "JUST_DATA",
            SQL = "select 2",
            Status = HistoryRunStatus.Unknown,
        });
        return viewModel;
    }
}
