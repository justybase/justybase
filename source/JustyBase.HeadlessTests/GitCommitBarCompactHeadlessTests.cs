using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>The commit message box and the Commit split button are one 26 px row each, like
/// the rest of the tool panes, instead of a tall 32/34 px pair.</summary>
public sealed class GitCommitBarCompactHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task CommitBar_UsesCompact26PxRows() => RunOnUi(() =>
    {
        var view = new GitView();
        var window = new Window { Width = 360, Height = 640, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        TextBox messageBox = view.GetVisualDescendants().OfType<TextBox>()
            .First(static box => box.PlaceholderText?.StartsWith("Message", StringComparison.Ordinal) == true);
        Assert.Equal(26, messageBox.Bounds.Height);

        var splitButton = view.GetVisualDescendants().OfType<SplitButton>().First();
        Assert.Equal(26, splitButton.Bounds.Height);
        Assert.Equal(12, splitButton.FontSize);

        window.Close();
    });
}
