using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using JustyBase.Core.Git;
using JustyBase.Editor;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Item hosts (virtualized lists, stack panels) measure their children with an infinite
/// height. A control that echoes that value back in <see cref="Layoutable.MeasureOverride"/>
/// makes Avalonia throw "Invalid size returned for Measure." for the whole window. The
/// commit graph lives in such a host, and the bookmark margin is measured the same way
/// while the editor initializes.
/// </summary>
public sealed class InfiniteHeightMeasureHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task GitGraphControl_InCommitRow_MeasuresFiniteInAnInfiniteHeightHost() => RunOnUi(() =>
    {
        var graph = new GitGraphControl
        {
            GraphRow = new GitGraphRow(
                Lane: 0,
                LaneCount: 2,
                PassingLanes: [1],
                IncomingEdges: [],
                OutgoingEdges: [new GitGraphEdge(0, 1)],
                IsMerge: false)
        };

        // Same shape as the commit list template: the graph sits beside the text in a
        // Grid, inside a vertical StackPanel (which measures children with +inf height).
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        row.Children.Add(graph);
        var subject = new TextBlock { Text = "Fix the layout crash" };
        Grid.SetColumn(subject, 1);
        row.Children.Add(subject);

        var host = new StackPanel { Children = { row } };
        var window = new Window { Width = 320, Height = 160, Content = host };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(double.IsFinite(graph.DesiredSize.Width));
        Assert.True(double.IsFinite(graph.DesiredSize.Height));
        Assert.Equal(28d, graph.DesiredSize.Width);

        // The row's height comes from the text; the graph stretches to it at arrange.
        Assert.True(graph.Bounds.Height > 0);
        Assert.True(double.IsFinite(graph.Bounds.Height));

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task GitGraphControl_DirectInfiniteMeasure_ReturnsFiniteDesiredSize() => RunOnUi(() =>
    {
        var graph = new GitGraphControl { LaneWidth = 14 };

        graph.Measure(new Size(240, double.PositiveInfinity));

        Assert.Equal(14d, graph.DesiredSize.Width);
        Assert.Equal(0d, graph.DesiredSize.Height);
        Assert.True(double.IsFinite(graph.DesiredSize.Height));

        // A finite offer is still honoured: the graph fills the row it is given.
        graph.Measure(new Size(240, 36));
        Assert.Equal(36d, graph.DesiredSize.Height);

        graph.Measure(new Size(240, double.PositiveInfinity));
        Assert.Equal(0d, graph.DesiredSize.Height);
    });

    [Fact]
    public Task BookmarkMargin_InfiniteMeasure_ReturnsFiniteDesiredSize() => RunOnUi(() =>
    {
        var editor = new SqlCodeEditor { Text = "first\nsecond\n" };
        var window = new Window { Content = editor, Width = 600, Height = 300 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var margin = editor.TextArea.LeftMargins.OfType<BookmarkMargin>().Single();
        Assert.True(double.IsFinite(margin.DesiredSize.Height));
        Assert.True(margin.Bounds.Height > 0);

        // Margins are laid out again from a fresh measure pass (e.g. a new document),
        // where the available height is not known yet.
        margin.Measure(new Size(margin.Width, double.PositiveInfinity));
        Assert.Equal(0d, margin.DesiredSize.Height);
        Assert.True(double.IsFinite(margin.DesiredSize.Height));

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });
}
