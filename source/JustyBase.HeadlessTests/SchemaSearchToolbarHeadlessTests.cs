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
        Point searchStart = search.TranslatePoint(new Point(0, 0), view)!.Value;
        Assert.True(searchStart.X <= 2,
            $"the search box starts at {searchStart.X:0}, leaving a gap left of the pane edge");
        Point filterRight = filter!.TranslatePoint(new Point(filter.Bounds.Width, 0), view)!.Value;
        Assert.True(filterRight.X <= view.Bounds.Width + 0.5,
            $"the filter button ends at {filterRight.X:0} in a {view.Bounds.Width:0} pane");

        window.Close();
    });

    [Fact]
    public Task WidePane_KeepsSearchBoxAtTheLeftEdge() => RunOnUi(() =>
    {
        var view = new SchemaSearchView();
        var window = new Window { Width = 760, Height = 300, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var search = view.FindControl<TextBox>("tb");
        var inline = view.FindControl<StackPanel>("InlineTools");
        Assert.NotNull(search);
        Assert.NotNull(inline);

        // A stretched TextBox constrained by MaxWidth is centred in its star column and
        // leaves an empty strip left of the search box (the pane looked "spaced out").
        Point searchStart = search!.TranslatePoint(new Point(0, 0), view)!.Value;
        Point searchEnd = search.TranslatePoint(new Point(search.Bounds.Width, 0), view)!.Value;
        Point inlineStart = inline!.TranslatePoint(new Point(0, 0), view)!.Value;
        Assert.True(searchStart.X <= 2, $"the search box starts at {searchStart.X:0} in a {view.Bounds.Width:0} pane");
        Assert.True(search.Bounds.Width >= 400, $"the search box only takes {search.Bounds.Width:0} px");
        Assert.True(searchEnd.X <= inlineStart.X + 0.5,
            $"the search box ends at {searchEnd.X:0}, overlapping the actions at {inlineStart.X:0}");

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
