using Avalonia.Media;
using JustyBase.Services.Terminal;

namespace JustyBase.Tests;

/// <summary>
/// The terminal's ANSI palette comes from dark-terminal conventions. On a light app
/// theme, bright yellow/green/cyan/white must be darkened while dark hues stay intact,
/// otherwise shell output is unreadable on the light background.
/// </summary>
public sealed class TerminalPaletteTests
{
    [Fact]
    public void BrightYellow_IsDarkenedButKeepsItsHue()
    {
        Color source = Color.Parse("#FFFF00");

        Color adapted = TerminalPalette.ForLightBackground(source);

        Assert.True(TerminalPalette.PerceivedLuminance(adapted) < 0.5);
        Assert.True(adapted.R > 0);
        Assert.True(adapted.G > 0);
        Assert.Equal(0, adapted.B);
        Assert.Equal(source.A, adapted.A);
    }

    [Theory]
    [InlineData("#000000")]
    [InlineData("#800000")]
    [InlineData("#008000")]
    [InlineData("#000080")]
    [InlineData("#0000FF")]
    [InlineData("#800080")]
    public void DarkAnsiColors_AreUnchanged(string hex)
    {
        Color source = Color.Parse(hex);

        Assert.Equal(source, TerminalPalette.ForLightBackground(source));
    }

    [Fact]
    public void White_BecomesAReadableGray()
    {
        Color adapted = TerminalPalette.ForLightBackground(Color.Parse("#FFFFFF"));

        Assert.True(TerminalPalette.PerceivedLuminance(adapted) < 0.5);
        Assert.True(adapted.R < 100);
    }

    [Fact]
    public void ContrastForeground_IsDarkOnALightBackground()
    {
        Color text = TerminalPalette.ContrastForeground(Color.Parse("#FFFF00"));

        Assert.True(TerminalPalette.PerceivedLuminance(text) < 0.3);
    }

    [Fact]
    public void ContrastForeground_IsLightOnADarkBackground()
    {
        Color text = TerminalPalette.ContrastForeground(Color.Parse("#000080"));

        Assert.True(TerminalPalette.PerceivedLuminance(text) > 0.7);
    }
}
