using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Controls.ResultGrid;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The left column panel replaces the old "go to column" box: find, show/hide and
/// scroll to columns without leaving the keyboard-friendly result toolbar.
/// </summary>
public sealed class ColumnSidebarHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task Sidebar_FiltersShowsHidesAndScrollsColumns() => RunOnUi(() =>
    {
        SqlResultsView view = SqlResultsFindFlowHeadlessTests.CreateView(out var vm);
        using var lease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        vm.GridVisible = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var sidebar = view.FindControl<Border>("ColumnSidebarBorder")!;
        var grid = view.FindControl<ResultGridControl>("ResultGrid")!;
        Assert.False(sidebar.IsVisible);
        Assert.NotNull(view.FindControl<TextBox>("columnFilterBox"));
        Assert.Null(view.FindControl<AutoCompleteBox>("columnAutoComplet"));

        vm.ToggleColumnSidebarCommand.Execute(null);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(sidebar.IsVisible);
        Assert.Equal(2, vm.ColumnSidebarItems.Count);
        Assert.Equal("A", vm.ColumnSidebarItems[0].Name);
        Assert.Equal("B", vm.ColumnSidebarItems[1].Name);

        vm.ColumnSidebarFilter = "B";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("B", Assert.Single(vm.ColumnSidebarItems).Name);

        var item = vm.ColumnSidebarItems[0];
        item.IsVisible = false;
        Assert.False(grid.IsColumnVisible(1));

        vm.SetAllColumnsVisibleCommand.Execute("False");
        Assert.False(grid.IsColumnVisible(0));
        Assert.False(grid.IsColumnVisible(1));

        vm.SetAllColumnsVisibleCommand.Execute("True");
        Assert.True(grid.IsColumnVisible(0));
        Assert.True(grid.IsColumnVisible(1));

        // A hidden column is revealed again when its name is clicked in the panel.
        vm.ColumnSidebarItems[0].IsVisible = false;
        Assert.False(grid.IsColumnVisible(1));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Button nameButton = view.GetVisualDescendants().OfType<Button>()
            .First(button => Equals(button.Content, "B"));
        nameButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(grid.IsColumnVisible(1));

        vm.ToggleColumnSidebarCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(sidebar.IsVisible);
        window.Close();
    });
}
