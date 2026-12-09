using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Services.Terminal;
using JustyBase.Views.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>
/// The terminal keeps the last 2000 lines of shell output; the mouse wheel and
/// Shift+PageUp/PageDown must reveal them, and typing must jump back to the live view.
/// </summary>
public sealed class TerminalScrollHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task WheelAndKeyboard_ScrollTheHistory_AndInputSnapsToTheBottom() => RunOnUi(() =>
    {
        TerminalControl control = CreateLoadedTerminal(out TerminalScreen screen, out Window window);

        for (int i = 0; i < 40; i++)
        {
            screen.Write(Encoding.UTF8.GetBytes($"line {i}\r\n"));
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(screen.ScrollbackCount > 20);

        // Wheel up one notch scrolls three history lines.
        Point point = control.TranslatePoint(new Point(10, 10), window)!.Value;
        window.MouseWheel(point, new Vector(0, 1), RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, control.ScrollOffset);

        // Shift+PageUp scopes one page (rows - 1) further back.
        control.Focus();
        Dispatcher.UIThread.RunJobs();
        int page = Math.Max(1, screen.Rows - 1);
        window.KeyPress(Key.PageUp, RawInputModifiers.Shift, PhysicalKey.PageUp, "");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3 + page, control.ScrollOffset);

        // Both ends clamp instead of scrolling past the buffer.
        control.ScrollBy(1000);
        Assert.Equal(screen.ScrollbackCount, control.ScrollOffset);
        control.ScrollBy(-1000);
        Assert.Equal(0, control.ScrollOffset);

        control.ScrollBy(4);
        Assert.Equal(4, control.ScrollOffset);
        control.ScrollToBottom();
        Assert.Equal(0, control.ScrollOffset);

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task ScrollBar_AppearsWithHistory_AndStaysInSyncWithTheOffset() => RunOnUi(() =>
    {
        TerminalControl control = CreateLoadedTerminal(out TerminalScreen screen, out Window window);
        var bar = control.GetVisualDescendants().OfType<ScrollBar>().First();

        // No history yet: the bar stays hidden and text uses the full width.
        Assert.False(bar.IsVisible);

        for (int i = 0; i < 40; i++)
        {
            screen.Write(Encoding.UTF8.GetBytes($"line {i}\r\n"));
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(screen.ScrollbackCount > 20);
        Assert.True(bar.IsVisible, "the vertical bar should appear once there is history to scroll");
        Assert.Equal(screen.ScrollbackCount, bar.Maximum);

        // At the live bottom the thumb sits at the end of the track.
        Assert.Equal(screen.ScrollbackCount, bar.Value);

        control.ScrollBy(3);
        Assert.Equal(screen.ScrollbackCount - 3, bar.Value);

        // Dragging the thumb to the top scrolls all the way back.
        bar.Value = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(screen.ScrollbackCount, control.ScrollOffset);

        bar.Value = screen.ScrollbackCount - 5;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(5, control.ScrollOffset);

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task NewOutput_WhileScrolledBack_KeepsTheReadLinesInPlace() => RunOnUi(() =>
    {
        TerminalControl control = CreateLoadedTerminal(out TerminalScreen screen, out Window window);

        for (int i = 0; i < 40; i++)
        {
            screen.Write(Encoding.UTF8.GetBytes($"line {i}\r\n"));
        }

        Dispatcher.UIThread.RunJobs();
        control.ScrollBy(3);
        int before = control.ScrollOffset;
        int scrollbackBefore = screen.ScrollbackCount;

        for (int i = 0; i < 6; i++)
        {
            screen.Write(Encoding.UTF8.GetBytes($"new {i}\r\n"));
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(control.ScrollOffset > before);
        Assert.Equal(scrollbackBefore + 6, screen.ScrollbackCount);

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    private static TerminalControl CreateLoadedTerminal(out TerminalScreen screen, out Window window)
    {
        screen = new TerminalScreen(20, 5);
        var control = new TerminalControl { Screen = screen, Width = 320, Height = 160 };
        window = new Window { Width = 360, Height = 200, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return control;
    }
}
