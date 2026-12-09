using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Core;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Controls.ResultGrid;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Models;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Services;
using JustyBase.Services.ResultGrid;
using JustyBase.ViewModels.Tools;
using JustyBase.Views.Tools;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Mounts the real SqlResultsView + SqlResultsViewModel (same wiring as the app)
/// and verifies the Ctrl+F search produces results through the TreeDataGrid host.
/// </summary>
public sealed class SqlResultsFindFlowHeadlessTests : HeadlessSessionTestBase
{
    internal static SqlResultsView CreateView(out SqlResultsViewModel vm)
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());

        vm = new SqlResultsViewModel(
            Mock.Of<IFactory>(),
            Mock.Of<IAvaloniaSpecificHelpers>(),
            Mock.Of<IClipboardService>(),
            appData.Object,
            Mock.Of<IMessageForUserTools>(),
            ISimpleLogger.EmptyLogger,
            Mock.Of<IResultGridActionRoutingService>(),
            Mock.Of<IActiveDocumentManager>(),
            new ResultGridClipboardService());

        var table = vm.CurrentResultsTable;
        table.Headers.Add("A");
        table.Headers.Add("B");
        table.TypeCodes = [TypeCode.String, TypeCode.Int32];
        for (int i = 0; i < 100; i++)
        {
            table.Rows.Add(new TableRow { Fields = [$"Name{i}", i] });
        }
        table.FilteredRows.AddRange(table.Rows);

        var services = new SqlResultsViewServices(
            Mock.Of<IResultGridSelectionService>(),
            Mock.Of<IResultGridStatsService>(),
            ISimpleLogger.EmptyLogger);

        var view = new SqlResultsView(services)
        {
            DataContext = vm
        };
        return view;
    }

    [Fact]
    public Task FullView_FindText_DebounceTimerFires() => RunWithAsyncUi(async () =>
    {
        var view = CreateView(out var vm);
        using var vmLease = vm;
        var window = new Window { Width = 700, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        vm.IsFindVisible = true;
        vm.FindText = "Name42";

        await WaitForFindAsync(vm);

        var grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        Assert.True(grid.FindMatchCount > 0, $"matches: {grid.FindMatchCount}");
        Assert.NotEqual("", vm.FindResultSummary);
        window.Close();
    });

    [Fact]
    public Task FullView_FindText_WithGrouping_FindsResults() => RunWithAsyncUi(async () =>
    {
        var view = CreateView(out var vm);
        using var vmLease = vm;
        var window = new Window { Width = 700, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        vm.GroupedColumns.Add("B");
        Dispatcher.UIThread.RunJobs();

        vm.IsFindVisible = true;
        vm.FindText = "Name42";
        vm.RefreshFind();

        await WaitForFindAsync(vm);

        var grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        Assert.True(grid.IsGrouped);
        Assert.True(grid.FindMatchCount > 0, $"matches: {grid.FindMatchCount}");
        window.Close();
    });

    [Fact]
    public Task FullView_FindText_AfterDetachReattach_FindsResults() => RunWithAsyncUi(async () =>
    {
        var view = CreateView(out var vm);
        using var vmLease = vm;
        var window = new Window { Width = 700, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        window.Content = null;
        Dispatcher.UIThread.RunJobs();
        window.Content = view;
        Dispatcher.UIThread.RunJobs();

        vm.IsFindVisible = true;
        vm.FindText = "Name42";
        vm.RefreshFind();

        await WaitForFindAsync(vm);

        var grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        Assert.True(grid.FindMatchCount > 0, $"matches: {grid.FindMatchCount}");
        window.Close();
    });

    [Fact]
    public Task FullView_DragHeaderToGroupingStrip_Groups() => RunOnUi(() =>
    {
        var view = CreateView(out var vm);
        using var vmLease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        vm.GridVisible = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        var cell = Assert.IsType<CellGrid>(grid.Content);
        Point start = grid.TranslatePoint(
            new Point(cell.GutterWidth + (cell.ColumnWidth(0) / 2), cell.GroupingAreaHeight + 12),
            window)!.Value;
        Point end = grid.TranslatePoint(new Point(cell.GutterWidth + (cell.ColumnWidth(0) / 2), 2), window)!.Value;

        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(
            grid.GroupColumns.Contains(0),
            $"group columns: {string.Join(',', grid.GroupColumns)}; columns={grid.Columns.Count}");
        Assert.Contains("A", vm.GroupedColumns);

        vm.GroupedColumns.Clear();
        Dispatcher.UIThread.RunJobs();
        Assert.False(grid.IsGrouped, "grouping is cleared again when the view model drops it");
        window.Close();
    });

    private static async Task WaitForFindAsync(SqlResultsViewModel vm)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (string.IsNullOrEmpty(vm.FindResultSummary) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private Task<bool> RunWithAsyncUi(Func<Task> action)
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            await action();
            return true;
        }, CancellationToken.None);
    }
}
