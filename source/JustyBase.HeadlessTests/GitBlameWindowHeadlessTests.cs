using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Common.Contracts;
using JustyBase.ViewModels;
using JustyBase.Views.OtherDialogs;

namespace JustyBase.HeadlessTests;

/// <summary>Blame window renders one row per attributed line with grouped gutters.</summary>
public sealed class GitBlameWindowHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task BlameWindow_ShowsAttributedLines() => RunOnUi(() =>
    {
        var lines = new[]
        {
            new GitBlameDisplayLine(1, "abcdef1", "Alice", "3d", "feat: add panel", "hello world", true, false),
            new GitBlameDisplayLine(2, "abcdef1", "Alice", "3d", "feat: add panel", "second line", false, false),
            new GitBlameDisplayLine(3, "0000000", "Not Committed Yet", "now", "Version of A.cs", "draft line", true, true),
        };
        var window = new GitBlameWindow { DataContext = new GitBlameViewModel("src/A.cs", lines) };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        var list = window.GetVisualDescendants().OfType<ListBox>().First();
        Assert.Equal(3, list.ItemCount);

        var texts = window.GetVisualDescendants().OfType<TextBlock>()
            .Select(static block => block.Text)
            .ToList();
        Assert.Contains("hello world", texts);
        Assert.Contains("draft line", texts);
        Assert.Contains("abcdef1", texts);

        window.Close();
    });
}
