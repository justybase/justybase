using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using JustyBase.Services.Terminal;
using System.Globalization;
using System.Text;

namespace JustyBase.Views.Tools;

/// <summary>
/// Renders a <see cref="TerminalScreen"/> as styled text runs and forwards keyboard
/// input to the attached <see cref="TerminalSession"/>. Cell metrics are measured
/// from the control font; the control resizes the screen (and PTY) to fit its bounds.
/// </summary>
public sealed class TerminalControl : Control
{
    public static readonly StyledProperty<TerminalScreen?> ScreenProperty =
        AvaloniaProperty.Register<TerminalControl, TerminalScreen?>(nameof(Screen));

    public static readonly StyledProperty<TerminalSession?> SessionProperty =
        AvaloniaProperty.Register<TerminalControl, TerminalSession?>(nameof(Session));

    private static readonly Typeface RegularTypeface = new("Cascadia Mono, Consolas, monospace", FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface BoldTypeface = new("Cascadia Mono, Consolas, monospace", FontStyle.Normal, FontWeight.Bold);
    private static readonly Typeface ItalicTypeface = new("Cascadia Mono, Consolas, monospace", FontStyle.Italic, FontWeight.Normal);
    private static readonly Typeface BoldItalicTypeface = new("Cascadia Mono, Consolas, monospace", FontStyle.Italic, FontWeight.Bold);

    private const double TerminalFontSize = 13;

    private TerminalScreen? _subscribedScreen;
    private bool _invalidateQueued;
    private double _charWidth = 7.2;
    private double _lineHeight = 16;
    private bool _metricsReady;

    static TerminalControl()
    {
        AffectsRender<TerminalControl>(ScreenProperty);
        FocusableProperty.OverrideDefaultValue<TerminalControl>(true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ScreenProperty)
        {
            OnScreenReplaced(change.GetOldValue<TerminalScreen?>(), change.GetNewValue<TerminalScreen?>());
        }
    }

    private void OnScreenReplaced(TerminalScreen? oldScreen, TerminalScreen? newScreen)
    {
        if (_subscribedScreen is not null)
        {
            _subscribedScreen.Changed -= OnScreenChanged;
        }

        _subscribedScreen = newScreen;
        if (_subscribedScreen is not null)
        {
            _subscribedScreen.Changed += OnScreenChanged;
        }

        _ = oldScreen;
        InvalidateVisual();
    }

    public TerminalScreen? Screen
    {
        get => GetValue(ScreenProperty);
        set => SetValue(ScreenProperty, value);
    }

    public TerminalSession? Session
    {
        get => GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Session is null)
        {
            return;
        }

        string? sequence = MapKey(e);
        if (sequence is null)
        {
            return;
        }

        Session.WriteInput(sequence);
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || Session is null || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        // Control characters are handled in OnKeyDown; text input carries printable text.
        if (e.Text.Any(static c => c < ' '))
        {
            return;
        }

        Session.WriteInput(e.Text);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        EnsureMetrics();
        if (Screen is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        int columns = Math.Max(1, (int)(Bounds.Width / _charWidth));
        int rows = Math.Max(1, (int)(Bounds.Height / _lineHeight));
        if (columns != Screen.Columns || rows != Screen.Rows)
        {
            if (Session is not null)
            {
                Session.Resize(columns, rows);
            }
            else
            {
                Screen.Resize(columns, rows);
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        IBrush backgroundBrush = ResolveBrush("SystemControlBackgroundAltHighBrush", Color.Parse("#1E1E1E"));
        context.FillRectangle(backgroundBrush, new Rect(Bounds.Size));

        if (Screen is null)
        {
            return;
        }

        EnsureMetrics();
        IBrush defaultForeground = ResolveBrush("SystemControlForegroundBaseHighBrush", Color.Parse("#E6E6E6"));

        var clip = new Rect(Bounds.Size);
        using (context.PushClip(clip))
        {
            for (int row = 0; row < Screen.Rows; row++)
            {
                DrawRow(context, Screen.GetLine(row), row, defaultForeground);
            }

            DrawCursor(context);
        }
    }

    private void DrawRow(DrawingContext context, TerminalLine line, int row, IBrush defaultForeground)
    {
        double y = row * _lineHeight;
        TerminalCell[] cells = line.Cells;
        int start = 0;
        while (start < cells.Length)
        {
            TerminalCellStyle style = cells[start].Style;
            int end = start + 1;
            while (end < cells.Length && cells[end].Style.Equals(style))
            {
                end++;
            }

            string text = new string(cells[start..end].Select(static cell => cell.Value == '\0' ? ' ' : cell.Value).ToArray());
            double x = start * _charWidth;
            double width = (end - start) * _charWidth;

            if (style.Background is { } background)
            {
                context.FillRectangle(new SolidColorBrush(background), new Rect(x, y, width, _lineHeight));
            }

            if (text.Trim().Length > 0 || style.Background is not null)
            {
                IBrush foreground = ForegroundBrush(style, defaultForeground);
                var formatted = new FormattedText(
                    text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    TypefaceFor(style), TerminalFontSize, foreground);
                context.DrawText(formatted, new Point(x, y));
            }

            start = end;
        }
    }

    private void DrawCursor(DrawingContext context)
    {
        if (Screen is null || !Screen.CursorVisible)
        {
            return;
        }

        var rect = new Rect(
            Screen.CursorColumn * _charWidth,
            Screen.CursorRow * _lineHeight,
            _charWidth,
            _lineHeight);
        IBrush accent = ResolveBrush("SystemAccentColor", Color.Parse("#2D6CDF"));
        context.DrawRectangle(null, new Pen(accent, 1.5), rect);
    }

    private static IBrush ForegroundBrush(TerminalCellStyle style, IBrush defaultForeground)
    {
        IBrush brush = style.Foreground is { } color ? new SolidColorBrush(color) : defaultForeground;
        if (style.Dim && brush is ISolidColorBrush solid)
        {
            Color solidColor = solid.Color;
            return new SolidColorBrush(Color.FromArgb(160, solidColor.R, solidColor.G, solidColor.B));
        }

        return brush;
    }

    private static Typeface TypefaceFor(TerminalCellStyle style) => (style.Bold, style.Italic) switch
    {
        (true, true) => BoldItalicTypeface,
        (true, false) => BoldTypeface,
        (false, true) => ItalicTypeface,
        _ => RegularTypeface,
    };

    private IBrush ResolveBrush(string resourceKey, Color fallbackColor) =>
        this.TryFindResource(resourceKey, out object? value) && value is IBrush brush
            ? brush
            : new SolidColorBrush(fallbackColor);

    private void EnsureMetrics()
    {
        if (_metricsReady)
        {
            return;
        }

        var sample = new FormattedText(
            "M", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            RegularTypeface, TerminalFontSize, Brushes.Black);
        if (sample.Width > 0)
        {
            _charWidth = sample.Width;
        }

        if (sample.Height > 0)
        {
            _lineHeight = sample.Height;
        }

        _metricsReady = true;
    }

    private void OnScreenChanged(AvaloniaPropertyChangedEventArgs e)
    {
        if (_subscribedScreen is not null)
        {
            _subscribedScreen.Changed -= OnScreenChanged;
        }

        _subscribedScreen = e.NewValue as TerminalScreen;
        if (_subscribedScreen is not null)
        {
            _subscribedScreen.Changed += OnScreenChanged;
        }

        InvalidateVisual();
    }

    private void OnScreenChanged(object? sender, EventArgs e)
    {
        if (_invalidateQueued)
        {
            return;
        }

        _invalidateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _invalidateQueued = false;
            InvalidateVisual();
        }, DispatcherPriority.Background);
    }

    private string? MapKey(KeyEventArgs e)
    {
        if (Session is null)
        {
            return null;
        }

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && e.Key is Key.V)
        {
            _ = PasteAsync();
            return string.Empty;
        }

        if (ctrl && e.Key is >= Key.A and <= Key.Z)
        {
            return new string((char)(e.Key - Key.A + 1), 1);
        }

        if (ctrl)
        {
            return e.Key switch
            {
                Key.Space => "\0",
                Key.OemBackslash => "\x1c",
                Key.OemCloseBrackets => "\x1d",
                Key.OemMinus => "\x1f",
                Key.D6 => "\x1e",
                _ => null,
            };
        }

        return e.Key switch
        {
            Key.Enter => "\r",
            Key.Back => "\x7f",
            Key.Tab => shift ? "\x1b[Z" : "\t",
            Key.Escape => "\x1b",
            Key.Up => "\x1b[A",
            Key.Down => "\x1b[B",
            Key.Right => "\x1b[C",
            Key.Left => "\x1b[D",
            Key.Home => "\x1b[H",
            Key.End => "\x1b[F",
            Key.Insert => "\x1b[2~",
            Key.Delete => "\x1b[3~",
            Key.PageUp => "\x1b[5~",
            Key.PageDown => "\x1b[6~",
            Key.F1 => "\x1bOP",
            Key.F2 => "\x1bOQ",
            Key.F3 => "\x1bOR",
            Key.F4 => "\x1bOS",
            Key.F5 => "\x1b[15~",
            Key.F6 => "\x1b[17~",
            Key.F7 => "\x1b[18~",
            Key.F8 => "\x1b[19~",
            Key.F9 => "\x1b[20~",
            Key.F10 => "\x1b[21~",
            Key.F11 => "\x1b[23~",
            Key.F12 => "\x1b[24~",
            _ => null,
        };
    }

    private async Task PasteAsync()
    {
        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null || Session is null)
        {
            return;
        }

        string? text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(text))
        {
            Session.WriteInput(Encoding.UTF8.GetBytes(text));
        }
    }
}
