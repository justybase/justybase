using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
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
    private const int WheelScrollLines = 3;
    private const double ScrollBarFallbackWidth = 12;

    private readonly ScrollBar vertical = new() { Orientation = Orientation.Vertical, AllowAutoHide = false, IsVisible = false };

    private TerminalScreen? _subscribedScreen;
    private bool _invalidateQueued;
    private bool _updatingBars;
    private bool _scrollBarVisible;
    private double _charWidth = 7.2;
    private double _lineHeight = 16;
    private bool _metricsReady;
    private int _scrollOffset;
    private int _lastScrollbackCount;
    private double _wheelRemainder;

    static TerminalControl()
    {
        AffectsRender<TerminalControl>(ScreenProperty);
        FocusableProperty.OverrideDefaultValue<TerminalControl>(true);
    }

    public TerminalControl()
    {
        // Window-level F3 bindings drive bookmark navigation; a focused terminal
        // must win so shells receive their own F3 escape sequence.
        KeyBindings.Add(CreateFunctionKeyBinding(Key.F3, "\x1bOR"));
        KeyBindings.Add(CreateFunctionKeyBinding(Key.F3, "\x1bOR", KeyModifiers.Shift));

        VisualChildren.Add(vertical);
        LogicalChildren.Add(vertical);
        vertical.PropertyChanged += OnScrollBarChanged;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    private KeyBinding CreateFunctionKeyBinding(Key key, string sequence, KeyModifiers modifiers = KeyModifiers.None) =>
        new()
        {
            Gesture = new KeyGesture(key, modifiers),
            Command = new RelayCommand(() => WriteKeySequence(sequence))
        };

    private void WriteKeySequence(string sequence)
    {
        if (Session is not { } session)
        {
            return;
        }

        ScrollToBottom();
        session.WriteInput(sequence);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ScreenProperty)
        {
            OnScreenReplaced(change.GetNewValue<TerminalScreen?>());
        }
    }

    private void OnScreenReplaced(TerminalScreen? newScreen)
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

        _scrollOffset = 0;
        _wheelRemainder = 0;
        _scrollBarVisible = false;
        vertical.IsVisible = false;
        _lastScrollbackCount = newScreen?.ScrollbackCount ?? 0;
        UpdateScrollBars();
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

    /// <summary>Lines scrolled back from the live screen; 0 shows the shell's current view.</summary>
    internal int ScrollOffset => _scrollOffset;

    internal void ScrollBy(int lines)
    {
        if (Screen is not { } screen || lines == 0)
        {
            return;
        }

        int maxOffset = screen.ScrollbackCount;
        long candidate = (long)_scrollOffset + lines;
        int next = (int)Math.Clamp(candidate, 0, maxOffset);
        if (next == _scrollOffset)
        {
            return;
        }

        _scrollOffset = next;
        UpdateScrollBars();
        InvalidateVisual();
    }

    internal void ScrollToBottom()
    {
        _wheelRemainder = 0;
        if (_scrollOffset == 0)
        {
            return;
        }

        _scrollOffset = 0;
        UpdateScrollBars();
        InvalidateVisual();
    }

    private double BarWidth => _scrollBarVisible || (Screen?.ScrollbackCount ?? 0) > 0
        ? (vertical.DesiredSize.Width > 0 ? vertical.DesiredSize.Width : ScrollBarFallbackWidth)
        : 0;

    private void UpdateScrollBars()
    {
        if (Screen is not { } screen)
        {
            vertical.IsVisible = false;
            return;
        }

        _updatingBars = true;
        try
        {
            vertical.Maximum = screen.ScrollbackCount;
            vertical.ViewportSize = screen.Rows;
            vertical.LargeChange = Math.Max(1, screen.Rows);
            vertical.SmallChange = WheelScrollLines;
            // ScrollBar value 0 is the top of the buffer; our offset 0 is the live bottom.
            vertical.Value = Math.Clamp(screen.ScrollbackCount - _scrollOffset, 0, screen.ScrollbackCount);
        }
        finally
        {
            _updatingBars = false;
        }
    }

    private void OnScrollBarChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_updatingBars || e.Property != RangeBase.ValueProperty || Screen is not { } screen)
        {
            return;
        }

        int next = Math.Clamp(screen.ScrollbackCount - (int)Math.Round(vertical.Value), 0, screen.ScrollbackCount);
        if (next == _scrollOffset)
        {
            return;
        }

        _scrollOffset = next;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Handled || Screen is null || e.Delta.Y == 0)
        {
            return;
        }

        // Keep fractional touchpad deltas so smooth scrolling does not lose motion.
        _wheelRemainder += e.Delta.Y * WheelScrollLines;
        int lines = (int)_wheelRemainder;
        if (lines == 0)
        {
            return;
        }

        _wheelRemainder -= lines;
        ScrollBy(lines);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        // Shift+PageUp/PageDown scroll the history like Windows Terminal and VS Code.
        if (Screen is { } screen
            && e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && e.Key is Key.PageUp or Key.PageDown)
        {
            ScrollBy(e.Key == Key.PageUp ? Math.Max(1, screen.Rows - 1) : -Math.Max(1, screen.Rows - 1));
            e.Handled = true;
            return;
        }

        if (Session is null)
        {
            return;
        }

        string? sequence = MapKey(e);
        if (sequence is null)
        {
            return;
        }

        ScrollToBottom();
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

        ScrollToBottom();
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
        SyncScreenSize();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        vertical.Measure(availableSize);
        return new Size(
            double.IsInfinity(availableSize.Width) ? Math.Max(ContentWidth(), 160) : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? Math.Max(ContentHeight(), 120) : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        bool shouldShow = (Screen?.ScrollbackCount ?? 0) > 0;
        vertical.IsVisible = shouldShow;
        if (shouldShow != _scrollBarVisible)
        {
            _scrollBarVisible = shouldShow;
            vertical.IsVisible = shouldShow;
            SyncScreenSize();
        }

        double barWidth = vertical.DesiredSize.Width > 0 ? vertical.DesiredSize.Width : ScrollBarFallbackWidth;
        vertical.Arrange(new Rect(
            Math.Max(0, finalSize.Width - barWidth), 0, barWidth, finalSize.Height));
        UpdateScrollBars();
        return finalSize;
    }

    private double ContentWidth() => Screen is { } screen
        ? screen.Columns * _charWidth + BarWidth
        : 160;

    private double ContentHeight() => Screen is { } screen
        ? screen.Rows * _lineHeight
        : 120;

    /// <summary>Resizes the screen (and PTY) to the text area, which excludes the scrollbar strip.</summary>
    private void SyncScreenSize()
    {
        EnsureMetrics();
        if (Screen is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        double textWidth = Math.Max(0, Bounds.Width - BarWidth);
        int columns = Math.Max(1, (int)(textWidth / _charWidth));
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

        int scrollbackCount = Screen.ScrollbackCount;
        if (_scrollOffset > scrollbackCount)
        {
            _scrollOffset = scrollbackCount;
        }

        int firstLine = scrollbackCount - _scrollOffset;
        double textWidth = Math.Max(0, Bounds.Width - BarWidth);
        var clip = new Rect(0, 0, textWidth, Bounds.Height);
        using (context.PushClip(clip))
        {
            for (int row = 0; row < Screen.Rows; row++)
            {
                int lineIndex = firstLine + row;
                TerminalLine line = lineIndex < scrollbackCount
                    ? Screen.GetScrollbackLine(lineIndex)
                    : Screen.GetLine(lineIndex - scrollbackCount);
                DrawRow(context, line, row, defaultForeground);
            }

            if (_scrollOffset == 0)
            {
                DrawCursor(context);
            }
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

        // A pending-wrap cursor sits one past the last column; draw it on the last cell
        // instead of half outside the right edge.
        int column = Math.Clamp(Screen.CursorColumn, 0, Math.Max(0, Screen.Columns - 1));
        int row = Math.Clamp(Screen.CursorRow, 0, Math.Max(0, Screen.Rows - 1));
        var rect = new Rect(
            column * _charWidth,
            row * _lineHeight,
            _charWidth,
            _lineHeight);
        IBrush accent = ResolveAccentBrush();
        context.DrawRectangle(null, new Pen(accent, 2), rect);
    }

    private IBrush ForegroundBrush(TerminalCellStyle style, IBrush defaultForeground)
    {
        IBrush brush;
        if (style.Foreground is { } foreground)
        {
            brush = new SolidColorBrush(ThemeColor(foreground));
        }
        else if (style.Background is { } background)
        {
            // Cells with only a background (selection, inverse video) need explicit
            // contrast: the theme default is wrong for half of the ANSI palette.
            brush = new SolidColorBrush(TerminalPalette.ContrastForeground(background));
        }
        else
        {
            brush = defaultForeground;
        }

        if (style.Dim && brush is ISolidColorBrush solid)
        {
            Color solidColor = solid.Color;
            return new SolidColorBrush(Color.FromArgb(160, solidColor.R, solidColor.G, solidColor.B));
        }

        return brush;
    }

    /// <summary>ANSI colors assume a dark terminal; soften the bright ones in light themes.</summary>
    private Color ThemeColor(Color color) =>
        ActualThemeVariant == ThemeVariant.Light
            ? TerminalPalette.ForLightBackground(color)
            : color;

    private static Typeface TypefaceFor(TerminalCellStyle style) => (style.Bold, style.Italic) switch
    {
        (true, true) => BoldItalicTypeface,
        (true, false) => BoldTypeface,
        (false, true) => ItalicTypeface,
        _ => RegularTypeface,
    };

    private IBrush ResolveBrush(string resourceKey, Color fallbackColor)
    {
        // Without the theme variant this resolves the Light dictionary even in the dark theme,
        // which painted a white terminal inside a dark window.
        if (this.TryFindResource(resourceKey, ActualThemeVariant, out object? value) && value is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(fallbackColor);
    }

    private IBrush ResolveAccentBrush()
    {
        // Fluent exposes SystemAccentColor as a Color, not a Brush.
        if (this.TryFindResource("SystemAccentColor", out object? colorValue) && colorValue is Color color)
        {
            return new SolidColorBrush(color);
        }

        if (this.TryFindResource("SystemAccentColorBrush", out object? brushValue) && brushValue is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(ActualThemeVariant == ThemeVariant.Light
            ? Color.Parse("#005FB8")
            : Color.Parse("#4CC2FF"));
    }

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
            if (Screen is { } screen)
            {
                int count = screen.ScrollbackCount;
                // Keep the lines the user is reading in place while new output scrolls.
                int growth = Math.Max(0, count - _lastScrollbackCount);
                if (_scrollOffset > 0)
                {
                    _scrollOffset = Math.Clamp(_scrollOffset + growth, 0, count);
                }

                _lastScrollbackCount = count;

                bool shouldShowBar = count > 0;
                if (shouldShowBar != _scrollBarVisible)
                {
                    // The text area gains/loses the scrollbar strip; re-arrange resizes the screen.
                    InvalidateArrange();
                }

                UpdateScrollBars();
            }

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
        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // AltGr reports Ctrl+Alt on European layouts; it must produce text, not control bytes.
        if (ctrl && !alt && e.Key is Key.V)
        {
            _ = PasteAsync();
            return string.Empty;
        }

        if (ctrl && !alt && e.Key is >= Key.A and <= Key.Z)
        {
            return new string((char)(e.Key - Key.A + 1), 1);
        }

        if (ctrl && !alt)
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

        if (alt)
        {
            return null;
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
        TerminalSession? session = Session;
        if (clipboard is null || session is null)
        {
            return;
        }

        string? text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(text))
        {
            ScrollToBottom();
            session.WriteInput(Encoding.UTF8.GetBytes(text));
        }
    }
}
