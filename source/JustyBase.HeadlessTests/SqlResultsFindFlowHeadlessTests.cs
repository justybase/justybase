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
    public Task FullView_DragHeaderToGroupingPanel_Groups() => RunOnUi(() =>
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
        var panel = view.FindControl<Border>("GroupingPanelBorder")!;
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
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);

        // The GROUP BY bar is hidden until a drag begins; start the drag first, then aim at it.
        window.MouseMove(start + new Point(12, -16), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(panel.IsVisible, "grouping panel should be revealed during a header drag");

        Point end = panel.TranslatePoint(
            new Point(panel.Bounds.Width / 2, panel.Bounds.Height / 2),
            window)!.Value;
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(dropped);
        Assert.True(
            grid.GroupColumns.Contains(0),
            $"group columns: {string.Join(',', grid.GroupColumns)}; " +
            $"columns={grid.Columns.Count}; droppedColumn={dropped.ColumnIndex}; " +
            $"start={start}; end={end}; panel={panel.Bounds}; drop={dropped.Position}");
        Assert.Contains("A", vm.GroupedColumns);
        Assert.True(panel.IsVisible, "grouping panel stays visible while grouping is active");

        vm.GroupedColumns.Clear();
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsVisible, "grouping panel hides again when grouping is removed");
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
