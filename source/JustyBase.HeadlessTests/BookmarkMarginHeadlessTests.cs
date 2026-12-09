using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Editor;

namespace JustyBase.HeadlessTests;

/// <summary>The editor exposes a bookmark margin as its first left margin and reports clicks on it.</summary>
public sealed class BookmarkMarginHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task MarginClick_InvokesToggleForClickedLine() => RunOnUi(() =>
    {
        var editor = new SqlCodeEditor { Text = "line one\nline two\nline three\n" };
        var window = new Window { Content = editor, Width = 600, Height = 300 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Contains(editor.TextArea.LeftMargins, static margin => margin is BookmarkMargin);

        int? toggledLine = null;
        editor.BookmarkToggled = line => toggledLine = line;
        editor.IsBookmarkedLine = static line => line == 2;

        var visualLine = editor.TextArea.TextView.VisualLines[1];
        double y = visualLine.VisualTop + (visualLine.Height / 2);
        Point click = editor.TranslatePoint(new Point(7, y), window)!.Value;

        window.MouseDown(click, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(click, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, toggledLine);

        window.Close();
    });
}
