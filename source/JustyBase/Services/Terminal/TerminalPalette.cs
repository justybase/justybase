using Avalonia.Media;

namespace JustyBase.Services.Terminal;

/// <summary>
/// ANSI colors are tuned for dark terminal backgrounds: bright yellow, green, cyan and
/// white are almost invisible on a light background. The terminal view keeps the hue but
/// lowers the luminance of those colors when the app uses a light theme, and picks a
/// contrasting default text color for cells that only set a background.
/// </summary>
internal static class TerminalPalette
{
    /// <summary>Colors at or below this perceived luminance stay untouched.</summary>
    private const double LightBackgroundMaxLuminance = 0.42;

    /// <summary>Darkening target for bright ANSI colors on a light background.</summary>
    private const double LightBackgroundTargetLuminance = 0.30;

    /// <summary>Above this background luminance, dark text is the readable choice.</summary>
    private const double ContrastThreshold = 0.50;

    private static readonly Color DarkText = Color.FromRgb(0x14, 0x14, 0x14);
    private static readonly Color LightText = Color.FromRgb(0xF2, 0xF2, 0xF2);

    /// <summary>Darkens colors that would be too bright for a light terminal background.</summary>
    public static Color ForLightBackground(Color color)
    {
        double luminance = PerceivedLuminance(color);
        if (luminance <= LightBackgroundMaxLuminance)
        {
            return color;
        }

        double scale = LightBackgroundTargetLuminance / luminance;
        return Color.FromArgb(
            color.A,
            Scale(color.R, scale),
            Scale(color.G, scale),
            Scale(color.B, scale));

        static byte Scale(byte channel, double factor) =>
            (byte)Math.Clamp((int)Math.Round(channel * factor), byte.MinValue, byte.MaxValue);
    }

    /// <summary>Text color that stays readable on an explicit ANSI background color.</summary>
    public static Color ContrastForeground(Color background) =>
        PerceivedLuminance(background) > ContrastThreshold ? DarkText : LightText;

    /// <summary>Perceived (Rec. 601) luminance in the 0..1 range.</summary>
    public static double PerceivedLuminance(Color color) =>
        ((0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B)) / 255.0;
}
