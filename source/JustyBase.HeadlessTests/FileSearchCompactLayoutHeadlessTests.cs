using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The file-search form is a narrow tool pane, so every field is one 26 px row and the
/// labels share that row instead of taking a line of their own above each input.
/// </summary>
public sealed class FileSearchCompactLayoutHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task FormFields_AreOneCompactRowEach() => RunOnUi(() =>
    {
        var view = new FileSearchView();
        var window = new Window { Width = 320, Height = 520, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        List<TextBox> visibleBoxes = view.GetVisualDescendants().OfType<TextBox>()
            .Where(static box => box.IsVisible && box.Bounds.Height > 0)
            .ToList();
        Assert.NotEmpty(visibleBoxes);
        Assert.All(visibleBoxes, box => Assert.Equal(26, box.Bounds.Height));

        // The include label sits on the same row as its input, not above it.
        TextBlock includeLabel = view.GetVisualDescendants().OfType<TextBlock>()
            .First(static block => block.Text == "files to include");
        TextBox includeBox = visibleBoxes.First(
            static box => box.PlaceholderText?.StartsWith("e.g. *.sql", StringComparison.Ordinal) == true);
        Assert.True(includeLabel.Bounds.Y <= includeBox.Bounds.Y + includeBox.Bounds.Height
                    && includeBox.Bounds.Y <= includeLabel.Bounds.Bottom,
            "the label and its input should share a row");

        window.Close();
    });
}
