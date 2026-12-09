using Avalonia.Media;
using System.Text;

namespace JustyBase.Services.Terminal;

/// <summary>Character attributes of one terminal cell. Null colors mean the terminal default.</summary>
public readonly record struct TerminalCellStyle(
    Color? Foreground = null,
    Color? Background = null,
    bool Bold = false,
    bool Dim = false,
    bool Italic = false,
    bool Underline = false,
    bool Inverse = false);

/// <summary>One cell of the terminal grid.</summary>
public struct TerminalCell
{
    public char Value;
    public TerminalCellStyle Style;

    public static TerminalCell Blank(TerminalCellStyle style = default) => new()
    {
        Value = ' ',
        Style = style with { Foreground = null, Inverse = false },
    };
}

/// <summary>One rendered line of the terminal (screen row or scrollback entry).</summary>
public sealed class TerminalLine
{
    public required TerminalCell[] Cells { get; init; }

    public string Text => string.Concat(Cells.Select(static cell => cell.Value == '\0' ? ' ' : cell.Value)).TrimEnd();
}

/// <summary>
/// Minimal VT100/xterm screen model: a character grid with scrollback, SGR colors
/// (16/256/RGB), cursor movement/erasure, scroll regions and the alternate screen.
/// Input is fed as raw terminal output bytes; rendering is left to the view control.
/// </summary>
public sealed class TerminalScreen
{
    private const int MaxScrollbackLines = 2000;

    private static readonly Color[] Palette16 =
    [
        Color.Parse("#000000"), Color.Parse("#800000"), Color.Parse("#008000"), Color.Parse("#808000"),
        Color.Parse("#000080"), Color.Parse("#800080"), Color.Parse("#008080"), Color.Parse("#C0C0C0"),
        Color.Parse("#808080"), Color.Parse("#FF0000"), Color.Parse("#00FF00"), Color.Parse("#FFFF00"),
        Color.Parse("#0000FF"), Color.Parse("#FF00FF"), Color.Parse("#00FFFF"), Color.Parse("#FFFFFF"),
    ];

    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly List<TerminalLine> _scrollback = [];
    private readonly StringBuilder _csiParams = new();

    // The PTY reader thread writes while the UI thread renders and resizes; every
    // access to the grid goes through this lock so a resize can never be observed
    // half-applied (new grid with old Columns/Rows).
    private readonly Lock _sync = new();

    private TerminalCell[,] _cells;
    private TerminalCell[,]? _savedMainCells;
    private int _cursorRow;
    private int _cursorCol;
    private int _savedCursorRow;
    private int _savedCursorCol;
    private TerminalCellStyle _savedStyle;
    private TerminalCellStyle _style;
    private bool _wrapPending;
    private bool _altScreen;
    private int _scrollTop;
    private int _scrollBottom;
    private bool _cursorVisible = true;
    private ParseState _state = ParseState.Ground;
    private bool _csiPrivate;
    private int _escapeState;

    public TerminalScreen(int columns = 80, int rows = 24)
    {
        Columns = Math.Max(1, columns);
        Rows = Math.Max(1, rows);
        _cells = BlankGrid();
        _scrollBottom = Rows - 1;
    }

    public event EventHandler? Changed;

    public int Columns { get; private set; }
    public int Rows { get; private set; }
    public int CursorRow => _cursorRow;
    public int CursorColumn => _cursorCol;
    public bool CursorVisible => _cursorVisible;

    public IReadOnlyList<TerminalLine> Scrollback
    {
        get
        {
            lock (_sync)
            {
                return _scrollback.ToArray();
            }
        }
    }

    /// <summary>Number of lines currently held above the live screen.</summary>
    public int ScrollbackCount
    {
        get
        {
            lock (_sync)
            {
                return _scrollback.Count;
            }
        }
    }

    /// <summary>One historical line, oldest first; used by the view's scrollback viewport.</summary>
    public TerminalLine GetScrollbackLine(int index)
    {
        lock (_sync)
        {
            if (index >= 0 && index < _scrollback.Count)
            {
                return _scrollback[index];
            }

            return new TerminalLine { Cells = new TerminalCell[Columns] };
        }
    }

    public IReadOnlyList<TerminalLine> Lines => Enumerable.Range(0, Rows).Select(GetLine).ToList();

    public TerminalLine GetLine(int row)
    {
        lock (_sync)
        {
            var cells = new TerminalCell[Columns];
            if (row >= 0 && row < Rows)
            {
                for (int col = 0; col < Columns; col++)
                {
                    cells[col] = _cells[row, col];
                }
            }

            return new TerminalLine { Cells = cells };
        }
    }

    public string GetText() => string.Join("\n", Lines.Select(static line => line.Text));

    public void Clear()
    {
        lock (_sync)
        {
            ClearCore();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ClearCore()
    {
        _cells = BlankGrid(eraseWithStyle: true);
        _scrollback.Clear();
        _cursorRow = 0;
        _cursorCol = 0;
        _wrapPending = false;
    }

    public void Resize(int columns, int rows)
    {
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        lock (_sync)
        {
            if (columns == Columns && rows == Rows)
            {
                return;
            }

            var resized = new TerminalCell[rows, columns];
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    resized[r, c] = r < Rows && c < Columns ? _cells[r, c] : TerminalCell.Blank();
                }
            }

            _cells = resized;
            Columns = columns;
            Rows = rows;
            _cursorRow = Math.Clamp(_cursorRow, 0, Rows - 1);
            _cursorCol = Math.Clamp(_cursorCol, 0, Columns - 1);
            _scrollTop = 0;
            _scrollBottom = Rows - 1;
            _wrapPending = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Write(ReadOnlySpan<byte> utf8)
    {
        lock (_sync)
        {
            char[] charBuffer = new char[Math.Max(64, utf8.Length * 2)];
            int decoded = _decoder.GetChars(utf8, charBuffer, flush: false);
            for (int i = 0; i < decoded; i++)
            {
                Feed(charBuffer[i]);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private enum ParseState
    {
        Ground,
        Escape,
        Csi,
        Osc,
        StringSkip,
    }

    private void Feed(char c)
    {
        switch (_state)
        {
            case ParseState.Ground:
                FeedGround(c);
                break;
            case ParseState.Escape:
                FeedEscape(c);
                break;
            case ParseState.Csi:
                FeedCsi(c);
                break;
            case ParseState.Osc:
                if (c == '\a')
                {
                    _state = ParseState.Ground;
                }
                else if (c == '\x1b')
                {
                    _state = ParseState.StringSkip;
                }

                break;
            case ParseState.StringSkip:
                if (c == '\\')
                {
                    _state = ParseState.Ground;
                }
                else if (c == '\a')
                {
                    _state = ParseState.Ground;
                }
                else if (c == '\x1b')
                {
                    // Stay: a following '\' ends the string; anything else restarts escape handling.
                }
                else
                {
                    _state = ParseState.Escape;
                    FeedEscape(c);
                }

                break;
        }
    }

    private void FeedGround(char c)
    {
        switch (c)
        {
            case '\x1b':
                _state = ParseState.Escape;
                _escapeState = 0;
                break;
            case '\r':
                _cursorCol = 0;
                _wrapPending = false;
                break;
            case '\n':
            case '\x0b':
            case '\x0c':
                _wrapPending = false;
                LineFeed();
                break;
            case '\b':
                _cursorCol = Math.Max(0, _cursorCol - 1);
                _wrapPending = false;
                break;
            case '\t':
                _wrapPending = false;
                _cursorCol = Math.Min(Columns - 1, (_cursorCol / 8 + 1) * 8);
                break;
            case '\a':
                break;
            default:
                if (c >= ' ')
                {
                    PutChar(c);
                }

                break;
        }
    }

    private void FeedEscape(char c)
    {
        switch (_escapeState)
        {
            case 0:
                switch (c)
                {
                    case '[':
                        _state = ParseState.Csi;
                        _csiParams.Clear();
                        _csiPrivate = false;
                        break;
                    case ']':
                        _state = ParseState.Osc;
                        break;
                    case 'P':
                    case 'X':
                    case '^':
                    case '_':
                        _state = ParseState.StringSkip;
                        break;
                    case '(':
                    case ')':
                    case '*':
                    case '+':
                    case '-':
                    case '.':
                    case '/':
                        _escapeState = 1;
                        break;
                    case '7':
                        SaveCursor();
                        _state = ParseState.Ground;
                        break;
                    case '8':
                        RestoreCursor();
                        _state = ParseState.Ground;
                        break;
                    case 'D':
                        LineFeed();
                        _state = ParseState.Ground;
                        break;
                    case 'E':
                        _cursorCol = 0;
                        LineFeed();
                        _state = ParseState.Ground;
                        break;
                    case 'M':
                        ReverseIndex();
                        _state = ParseState.Ground;
                        break;
                    case 'c':
                        ResetAll();
                        _state = ParseState.Ground;
                        break;
                    default:
                        _state = ParseState.Ground;
                        break;
                }

                break;
            case 1:
                _state = ParseState.Ground;
                _escapeState = 0;
                break;
        }
    }

    private void FeedCsi(char c)
    {
        if (c is >= '\x40' and <= '\x7e')
        {
            ExecuteCsi(c);
            _state = ParseState.Ground;
            _csiParams.Clear();
        }
        else if (c == '\x1b')
        {
            _state = ParseState.Escape;
            _escapeState = 0;
        }
        else
        {
            if (c == '?' && _csiParams.Length == 0)
            {
                _csiPrivate = true;
            }
            else
            {
                _csiParams.Append(c);
            }
        }
    }

    private int[] ParseParams()
    {
        string text = _csiParams.ToString();
        if (text.Length == 0)
        {
            return [];
        }

        string[] parts = text.Split(';');
        var values = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            values[i] = int.TryParse(parts[i], out int parsed) ? parsed : -1;
        }

        return values;
    }

    private int Param(int[] parameters, int index, int fallback)
    {
        if (index >= parameters.Length || parameters[index] < 0)
        {
            return fallback;
        }

        return parameters[index] == 0 ? fallback : parameters[index];
    }

    private void ExecuteCsi(char final)
    {
        int[] p = ParseParams();
        switch (final)
        {
            case 'A':
                _cursorRow = Math.Max(_scrollTop, _cursorRow - Param(p, 0, 1));
                _wrapPending = false;
                break;
            case 'B':
                _cursorRow = Math.Min(_scrollBottom, _cursorRow + Param(p, 0, 1));
                _wrapPending = false;
                break;
            case 'C':
                _cursorCol = Math.Min(Columns - 1, _cursorCol + Param(p, 0, 1));
                _wrapPending = false;
                break;
            case 'D':
                _cursorCol = Math.Max(0, _cursorCol - Param(p, 0, 1));
                _wrapPending = false;
                break;
            case 'G':
            case '`':
                _cursorCol = Math.Clamp(Param(p, 0, 1) - 1, 0, Columns - 1);
                _wrapPending = false;
                break;
            case 'd':
                _cursorRow = Math.Clamp(Param(p, 0, 1) - 1, 0, Rows - 1);
                _wrapPending = false;
                break;
            case 'H':
            case 'f':
                _cursorRow = Math.Clamp(Param(p, 0, 1) - 1, 0, Rows - 1);
                _cursorCol = Math.Clamp(Param(p, 1, 1) - 1, 0, Columns - 1);
                _wrapPending = false;
                break;
            case 'J':
                EraseDisplay(Param(p, 0, 0));
                break;
            case 'K':
                EraseLine(Param(p, 0, 0));
                break;
            case 'L':
                InsertLines(Param(p, 0, 1));
                break;
            case 'M':
                DeleteLines(Param(p, 0, 1));
                break;
            case 'P':
                DeleteChars(Param(p, 0, 1));
                break;
            case '@':
                InsertBlanks(Param(p, 0, 1));
                break;
            case 'X':
                EraseChars(Param(p, 0, 1));
                break;
            case 'S':
                ScrollUp(Param(p, 0, 1));
                break;
            case 'T':
                ScrollDown(Param(p, 0, 1));
                break;
            case 'b':
                RepeatLastChar(Param(p, 0, 1));
                break;
            case 'm':
                if (!_csiPrivate)
                {
                    ApplySgr(p);
                }

                break;
            case 'r':
                SetScrollRegion(p);
                break;
            case 's':
                SaveCursor();
                break;
            case 'u':
                RestoreCursor();
                break;
            case 'h':
            case 'l':
                if (_csiPrivate)
                {
                    ApplyPrivateMode(p, enabled: final == 'h');
                }

                break;
        }
    }

    private void ApplyPrivateMode(int[] parameters, bool enabled)
    {
        foreach (int mode in parameters)
        {
            switch (mode)
            {
                case 25:
                    _cursorVisible = enabled;
                    break;
                case 47:
                case 1047:
                    SetAltScreen(enabled, saveCursor: false);
                    break;
                case 1048:
                    if (enabled)
                    {
                        SaveCursor();
                    }
                    else
                    {
                        RestoreCursor();
                    }

                    break;
                case 1049:
                    SetAltScreen(enabled, saveCursor: true);
                    break;
            }
        }
    }

    private void SetAltScreen(bool enabled, bool saveCursor)
    {
        if (enabled == _altScreen)
        {
            return;
        }

        if (enabled)
        {
            if (saveCursor)
            {
                SaveCursor();
            }

            _savedMainCells = _cells;
            _cells = BlankGrid();
            _altScreen = true;
        }
        else
        {
            if (_savedMainCells is not null)
            {
                _cells = _savedMainCells;
                _savedMainCells = null;
            }

            _altScreen = false;
            if (saveCursor)
            {
                RestoreCursor();
            }
        }

        _cursorRow = Math.Clamp(_cursorRow, 0, Rows - 1);
        _cursorCol = Math.Clamp(_cursorCol, 0, Columns - 1);
        _wrapPending = false;
    }

    private void ApplySgr(int[] parameters)
    {
        if (parameters.Length == 0)
        {
            _style = default;
            return;
        }

        for (int i = 0; i < parameters.Length; i++)
        {
            int code = parameters[i] < 0 ? 0 : parameters[i];
            switch (code)
            {
                case 0:
                    _style = default;
                    break;
                case 1:
                    _style = _style with { Bold = true };
                    break;
                case 2:
                    _style = _style with { Dim = true };
                    break;
                case 3:
                    _style = _style with { Italic = true };
                    break;
                case 4:
                    _style = _style with { Underline = true };
                    break;
                case 7:
                    _style = _style with { Inverse = true };
                    break;
                case 22:
                    _style = _style with { Bold = false, Dim = false };
                    break;
                case 23:
                    _style = _style with { Italic = false };
                    break;
                case 24:
                    _style = _style with { Underline = false };
                    break;
                case 27:
                    _style = _style with { Inverse = false };
                    break;
                case 39:
                    _style = _style with { Foreground = null };
                    break;
                case 49:
                    _style = _style with { Background = null };
                    break;
                case 38:
                case 48:
                    i += ApplyExtendedColor(parameters, i, code == 38);
                    break;
                default:
                    if (code is >= 30 and <= 37)
                    {
                        _style = _style with { Foreground = Palette16[code - 30] };
                    }
                    else if (code is >= 40 and <= 47)
                    {
                        _style = _style with { Background = Palette16[code - 40] };
                    }
                    else if (code is >= 90 and <= 97)
                    {
                        _style = _style with { Foreground = Palette16[code - 90 + 8] };
                    }
                    else if (code is >= 100 and <= 107)
                    {
                        _style = _style with { Background = Palette16[code - 100 + 8] };
                    }

                    break;
            }
        }
    }

    private int ApplyExtendedColor(int[] parameters, int index, bool foreground)
    {
        if (index + 1 >= parameters.Length)
        {
            return 0;
        }

        Color? color = null;
        int consumed = 0;
        if (parameters[index + 1] == 5 && index + 2 < parameters.Length)
        {
            color = ColorFrom256(parameters[index + 2]);
            consumed = 2;
        }
        else if (parameters[index + 1] == 2 && index + 4 < parameters.Length)
        {
            color = Color.FromArgb(255,
                (byte)Math.Clamp(parameters[index + 2], 0, 255),
                (byte)Math.Clamp(parameters[index + 3], 0, 255),
                (byte)Math.Clamp(parameters[index + 4], 0, 255));
            consumed = 4;
        }

        if (color is not null)
        {
            _style = foreground
                ? _style with { Foreground = color }
                : _style with { Background = color };
        }

        return consumed;
    }

    private static Color ColorFrom256(int index)
    {
        index = Math.Clamp(index, 0, 255);
        if (index < 16)
        {
            return Palette16[index];
        }

        if (index >= 232)
        {
            int gray = 8 + ((index - 232) * 10);
            return Color.FromArgb(255, (byte)gray, (byte)gray, (byte)gray);
        }

        int remaining = index - 16;
        int r = Component(remaining / 36);
        int g = Component(remaining / 6 % 6);
        int b = Component(remaining % 6);
        return Color.FromArgb(255, (byte)r, (byte)g, (byte)b);

        static int Component(int level) => level == 0 ? 0 : 55 + level * 40;
    }

    private void PutChar(char c)
    {
        if (_wrapPending)
        {
            _cursorCol = 0;
            LineFeed();
            _wrapPending = false;
        }

        TerminalCellStyle style = _style;
        if (_style.Inverse)
        {
            style = style with { Foreground = _style.Background, Background = _style.Foreground };
        }

        _cells[_cursorRow, _cursorCol] = new TerminalCell { Value = c, Style = style };
        if (_cursorCol == Columns - 1)
        {
            _wrapPending = true;
        }
        else
        {
            _cursorCol++;
        }
    }

    private void RepeatLastChar(int count)
    {
        // Char just written sits left of the cursor (or at the last column when wrap is pending).
        int col = _wrapPending ? Columns - 1 : Math.Max(0, _cursorCol - 1);
        char c = _cells[_cursorRow, col].Value;
        if (c == ' ' || c == '\0')
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            PutChar(c);
        }
    }

    private void LineFeed()
    {
        if (_cursorRow == _scrollBottom)
        {
            ScrollUp(1, regionOnly: true);
        }
        else if (_cursorRow < Rows - 1)
        {
            _cursorRow++;
        }
    }

    private void ReverseIndex()
    {
        if (_cursorRow == _scrollTop)
        {
            ScrollDown(1, regionOnly: true);
        }
        else if (_cursorRow > 0)
        {
            _cursorRow--;
        }
    }

    private void ScrollUp(int count, bool regionOnly = false)
    {
        int top = regionOnly ? _scrollTop : 0;
        int bottom = regionOnly ? _scrollBottom : Rows - 1;
        int shift = Math.Min(count, bottom - top + 1);
        for (int i = 0; i < shift; i++)
        {
            if (top == 0 && !_altScreen)
            {
                PushScrollback(GetLine(top));
            }

            for (int r = top; r < bottom; r++)
            {
                CopyRow(r + 1, r);
            }

            ClearRow(bottom);
        }
    }

    private void ScrollDown(int count, bool regionOnly = false)
    {
        int top = regionOnly ? _scrollTop : 0;
        int bottom = regionOnly ? _scrollBottom : Rows - 1;
        int shift = Math.Min(count, bottom - top + 1);
        for (int i = 0; i < shift; i++)
        {
            for (int r = bottom; r > top; r--)
            {
                CopyRow(r - 1, r);
            }

            ClearRow(top);
        }
    }

    private void PushScrollback(TerminalLine line)
    {
        _scrollback.Add(line);
        if (_scrollback.Count > MaxScrollbackLines)
        {
            _scrollback.RemoveAt(0);
        }
    }

    private void CopyRow(int from, int to)
    {
        for (int c = 0; c < Columns; c++)
        {
            _cells[to, c] = _cells[from, c];
        }
    }

    private void ClearRow(int row)
    {
        for (int c = 0; c < Columns; c++)
        {
            _cells[row, c] = BlankCell();
        }
    }

    private void InsertLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom)
        {
            return;
        }

        int shift = Math.Min(count, _scrollBottom - _cursorRow + 1);
        for (int i = 0; i < shift; i++)
        {
            for (int r = _scrollBottom; r > _cursorRow; r--)
            {
                CopyRow(r - 1, r);
            }

            ClearRow(_cursorRow);
        }
    }

    private void DeleteLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom)
        {
            return;
        }

        int shift = Math.Min(count, _scrollBottom - _cursorRow + 1);
        for (int i = 0; i < shift; i++)
        {
            for (int r = _cursorRow; r < _scrollBottom; r++)
            {
                CopyRow(r + 1, r);
            }

            ClearRow(_scrollBottom);
        }
    }

    private void InsertBlanks(int count)
    {
        int shift = Math.Min(count, Columns - _cursorCol);
        for (int c = Columns - 1; c >= _cursorCol + shift; c--)
        {
            _cells[_cursorRow, c] = _cells[_cursorRow, c - shift];
        }

        for (int c = _cursorCol; c < _cursorCol + shift; c++)
        {
            _cells[_cursorRow, c] = BlankCell();
        }
    }

    private void DeleteChars(int count)
    {
        int shift = Math.Min(count, Columns - _cursorCol);
        for (int c = _cursorCol; c < Columns - shift; c++)
        {
            _cells[_cursorRow, c] = _cells[_cursorRow, c + shift];
        }

        for (int c = Columns - shift; c < Columns; c++)
        {
            _cells[_cursorRow, c] = BlankCell();
        }
    }

    private void EraseChars(int count)
    {
        int end = Math.Min(Columns, _cursorCol + Math.Max(1, count));
        for (int c = _cursorCol; c < end; c++)
        {
            _cells[_cursorRow, c] = BlankCell();
        }
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (int r = _cursorRow + 1; r < Rows; r++)
                {
                    ClearRow(r);
                }

                break;
            case 1:
                for (int r = 0; r < _cursorRow; r++)
                {
                    ClearRow(r);
                }

                EraseLine(1);
                break;
            case 2:
            case 3:
                for (int r = 0; r < Rows; r++)
                {
                    ClearRow(r);
                }

                if (mode == 3 && !_altScreen)
                {
                    _scrollback.Clear();
                }

                break;
        }
    }

    private void EraseLine(int mode)
    {
        // 0: cursor to end, 1: start to cursor, 2: whole line.
        int from = mode is 1 or 2 ? 0 : _cursorCol;
        int to = mode == 1 ? _cursorCol + 1 : Columns;
        for (int c = from; c < to; c++)
        {
            _cells[_cursorRow, c] = BlankCell();
        }
    }

    private void SetScrollRegion(int[] parameters)
    {
        int top = Param(parameters, 0, 1) - 1;
        int bottom = Param(parameters, 1, Rows) - 1;
        if (bottom > top && top >= 0 && bottom < Rows)
        {
            _scrollTop = top;
            _scrollBottom = bottom;
        }
        else
        {
            _scrollTop = 0;
            _scrollBottom = Rows - 1;
        }

        _cursorRow = _scrollTop;
        _cursorCol = 0;
        _wrapPending = false;
    }

    private void SaveCursor()
    {
        _savedCursorRow = _cursorRow;
        _savedCursorCol = _cursorCol;
        _savedStyle = _style;
    }

    private void RestoreCursor()
    {
        _cursorRow = Math.Clamp(_savedCursorRow, 0, Rows - 1);
        _cursorCol = Math.Clamp(_savedCursorCol, 0, Columns - 1);
        _style = _savedStyle;
        _wrapPending = false;
    }

    private void ResetAll()
    {
        ClearCore();
        _style = default;
        _scrollTop = 0;
        _scrollBottom = Rows - 1;
        _cursorVisible = true;
        _altScreen = false;
        _savedMainCells = null;
        _state = ParseState.Ground;
    }

    private TerminalCell BlankCell() => TerminalCell.Blank(_style);

    private TerminalCell[,] BlankGrid(bool eraseWithStyle = false) =>
        BlankGrid(eraseWithStyle ? _style : default);

    private TerminalCell[,] BlankGrid(TerminalCellStyle style)
    {
        var grid = new TerminalCell[Rows, Columns];
        TerminalCell blank = TerminalCell.Blank(style);
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Columns; c++)
            {
                grid[r, c] = blank;
            }
        }

        return grid;
    }
}
