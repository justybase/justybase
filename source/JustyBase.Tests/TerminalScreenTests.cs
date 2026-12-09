using JustyBase.Services.Terminal;
using System.Text;

namespace JustyBase.Tests;

public sealed class TerminalScreenTests
{
    private static TerminalScreen Feed(string text, int columns = 10, int rows = 3)
    {
        var screen = new TerminalScreen(columns, rows);
        screen.Write(Encoding.UTF8.GetBytes(text));
        return screen;
    }

    [Fact]
    public void Plain_text_and_crlf_render_lines()
    {
        TerminalScreen screen = Feed("hello\r\nworld\r\n");

        Assert.Equal("hello", screen.GetLine(0).Text);
        Assert.Equal("world", screen.GetLine(1).Text);
        Assert.Equal(2, screen.CursorRow);
        Assert.Equal(0, screen.CursorColumn);
    }

    [Fact]
    public void Wrap_is_deferred_until_next_character()
    {
        TerminalScreen screen = Feed("0123456789", columns: 10, rows: 2);

        Assert.Equal(0, screen.CursorRow);
        Assert.Equal("0123456789", screen.GetLine(0).Text);

        screen.Write(Encoding.UTF8.GetBytes("X"));
        Assert.Equal(1, screen.CursorRow);
        Assert.Equal("X", screen.GetLine(1).Text);
    }

    [Fact]
    public void Cursor_moves_and_erase_line_work()
    {
        TerminalScreen screen = Feed("abcdef\r\x1b[3C\x1b[K");

        Assert.Equal("abc", screen.GetLine(0).Text);
        Assert.Equal(3, screen.CursorColumn);
    }

    [Fact]
    public void Erase_line_mode_2_clears_the_whole_line()
    {
        // ESC[2K must clear from column 0 even with the cursor mid-line.
        TerminalScreen screen = Feed("abcdef\r\x1b[3C\x1b[2K");

        Assert.Equal(string.Empty, screen.GetLine(0).Text);
        Assert.Equal(3, screen.CursorColumn);
    }

    [Fact]
    public void Sgr_basic_256_and_rgb_colors_apply()
    {
        TerminalScreen screen = Feed("\x1b[31mR\x1b[38;5;200mP\x1b[48;2;10;20;30mB\x1b[0mD");

        Assert.Equal("RPBD", screen.GetLine(0).Text);
        Assert.Equal(Avalonia.Media.Color.Parse("#800000"), screen.GetLine(0).Cells[0].Style.Foreground);
        Assert.NotNull(screen.GetLine(0).Cells[1].Style.Foreground);
        Assert.Equal(Avalonia.Media.Color.FromArgb(255, 10, 20, 30), screen.GetLine(0).Cells[2].Style.Background);
        Assert.Null(screen.GetLine(0).Cells[3].Style.Foreground);
    }

    [Fact]
    public void Inverse_swaps_colors_at_write()
    {
        TerminalScreen screen = Feed("\x1b[31;44m\x1b[7mX");

        TerminalCellStyle style = screen.GetLine(0).Cells[0].Style;
        Assert.Equal(Avalonia.Media.Color.Parse("#000080"), style.Foreground);
        Assert.Equal(Avalonia.Media.Color.Parse("#800000"), style.Background);
    }

    [Fact]
    public void Osc_sequences_are_consumed_not_printed()
    {
        TerminalScreen screen = Feed("\x1b]0;window title\ahello");

        Assert.Equal("hello", screen.GetLine(0).Text);
    }

    [Fact]
    public void Alt_screen_swaps_and_restores_main_content()
    {
        TerminalScreen screen = Feed("main\r\n\x1b[?1049halt\x1b[Halt\x1b[?1049l");

        Assert.Equal("main", screen.GetLine(0).Text);
    }

    [Fact]
    public void Scrolling_pushes_lines_to_scrollback()
    {
        TerminalScreen screen = Feed("one\r\ntwo\r\nthree\r\nfour", rows: 3);

        Assert.Equal("two", screen.GetLine(0).Text);
        Assert.Equal("four", screen.GetLine(2).Text);
        Assert.Single(screen.Scrollback);
        Assert.Equal("one", screen.Scrollback[0].Text);
        Assert.Equal(1, screen.ScrollbackCount);
        Assert.Equal("one", screen.GetScrollbackLine(0).Text);
    }

    [Fact]
    public void Utf8_split_across_writes_decodes()
    {
        var screen = new TerminalScreen(10, 2);
        byte[] bytes = Encoding.UTF8.GetBytes("héllo");
        screen.Write(bytes.AsSpan(0, 2)); // splits the 'é' sequence
        screen.Write(bytes.AsSpan(2));

        Assert.Equal("héllo", screen.GetLine(0).Text);
    }

    [Fact]
    public void Backspace_and_tab_move_cursor()
    {
        TerminalScreen screen = Feed("ab\b\tX");

        Assert.Equal(9, screen.CursorColumn);
        Assert.StartsWith("a", screen.GetLine(0).Text);
        Assert.EndsWith("X", screen.GetLine(0).Text);
    }
}
