using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The schema-search toolbar has to survive a docked tool pane: the search box takes the free
/// width and the connection picker plus the three actions fold into one right-edge overflow
/// button once the pane can no longer hold them side by side.
/// </summary>
public sealed class SchemaSearchToolbarHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task NormalWidth_KeepsActionsInline() => RunOnUi(() =>
    {
        var view = new SchemaSearchView();
        var window = new Window { Width = 380, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var inline = view.FindControl<StackPanel>("InlineTools");
        var more = view.FindControl<Button>("MoreButton");
        var search = view.FindControl<TextBox>("tb");
        var filter = view.FindControl<ToggleButton>("showFilter");
        Assert.NotNull(inline);
        Assert.NotNull(more);
        Assert.NotNull(search);
        Assert.NotNull(filter);
        Assert.True(inline!.IsVisible);
        Assert.False(more!.IsVisible);
        Assert.NotNull(more.Flyout);
        Assert.True(search!.Bounds.Width >= 48);
        Point filterRight = filter!.TranslatePoint(new Point(filter.Bounds.Width, 0), view)!.Value;
        Assert.True(filterRight.X <= view.Bounds.Width + 0.5,
            $"the filter button ends at {filterRight.X:0} in a {view.Bounds.Width:0} pane");

        window.Close();
    });

    [Fact]
    public Task NarrowWidth_FoldsActionsIntoOverflow() => RunOnUi(() =>
    {
        var view = new SchemaSearchView();
        var window = new Window { Width = 240, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var inline = view.FindControl<StackPanel>("InlineTools");
        var more = view.FindControl<Button>("MoreButton");
        var search = view.FindControl<TextBox>("tb");
        Assert.NotNull(inline);
        Assert.NotNull(more);
        Assert.NotNull(search);
        Assert.False(inline!.IsVisible);
        Assert.True(more!.IsVisible);
        Assert.True(search!.Bounds.Width >= 48);
        Assert.True(search.Bounds.Right <= view.Bounds.Width + 0.5,
            $"the search box ends at {search.Bounds.Right:0} in a {view.Bounds.Width:0} pane");

        window.Close();
    });

    [Fact]
    public Task SettingsToggles_KeepTheirFullTrackHeight() => RunOnUi(() =>
    {
        var view = new SchemaSearchView();
        var window = new Window { Width = 380, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        List<ToggleSwitch> toggles = view.GetVisualDescendants().OfType<ToggleSwitch>().ToList();
        Assert.NotEmpty(toggles);
        // Forcing Height=22 clipped the Fluent switch track at the bottom.
        Assert.All(toggles, toggle => Assert.True(toggle.Bounds.Height >= 27,
            $"toggle bounds height {toggle.Bounds.Height:0} clips the switch track"));

        window.Close();
    });
}
