using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.ViewModels.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The columns-panel toggle used to sit flush against the pane's top-left edge with an icon
/// that filled the whole button, and the indeterminate progress bar above it read as a stray
/// dash. The toolbar now has breathing room, the icon is 16 px, and the bar is a neat 3 px line.
/// </summary>
public sealed class ResultToolbarButtonHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task ColumnsButton_SitsInsideTheToolbarWithASmallIcon() => RunOnUi(() =>
    {
        var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
        using var lease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var button = view.FindControl<ToggleButton>("columnsBt");
        Assert.NotNull(button);
        var icon = Assert.IsType<PathIcon>(button!.Content);
        Assert.Equal(16, icon.Width);
        Assert.Equal(16, icon.Height);

        // Not flush against the pane edge: the toolbar margin and the button's own top offset
        // keep it clear of the splitter/progress row above.
        Point at = button.TranslatePoint(new Point(0, 0), view)!.Value;
        Assert.True(at.X >= 4, $"button starts at x={at.X:0}");
        Assert.True(at.Y >= 4, $"button starts at y={at.Y:0}");

        window.Close();
    });

    [Fact]
    public Task LoadingProgressBar_IsAThinLineAboveTheToolbar() => RunOnUi(() =>
    {
        var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
        using var lease = vm;
        var window = new Window { Width = 900, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        vm.DataLoadingInProgress = true;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var progress = view.GetVisualDescendants().OfType<ProgressBar>().First();
        Assert.Equal(3, progress.Bounds.Height);
        Assert.True(progress.IsVisible);

        var button = view.FindControl<ToggleButton>("columnsBt")!;
        double progressBottom = progress.TranslatePoint(new Point(0, progress.Bounds.Height), view)!.Value.Y;
        double buttonTop = button.TranslatePoint(new Point(0, 0), view)!.Value.Y;
        Assert.True(progressBottom <= buttonTop,
            $"progress bar bottom {progressBottom:0} overlaps the toolbar button at y={buttonTop:0}");

        window.Close();
    });
}
