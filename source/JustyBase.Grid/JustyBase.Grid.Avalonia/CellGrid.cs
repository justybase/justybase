using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaGrid = Avalonia.Controls.Grid;

namespace JustyBase.GridEngine.Avalonia;

/// <summary>
/// A result grid drawn as one control: column headers along the top, row numbers down the side,
/// both held in place while the cells scroll. Only the cells on screen are drawn, each one's text
/// laid out once and kept while it stays there, so a sheet of a million rows scrolls as one of ten.
/// This is the renderer of the C1 variant: Passenger's <c>CellGrid</c> adapted to the table model
/// and look of the production JustyBase result grid — typed formatting (<c>NULL</c> as a badge,
/// booleans as <c>✓ true</c>/<c>✗ false</c> text, numbers right-aligned), type badges and header
/// actions (filter, pin, group), a frozen column split, group header rows with aggregate cells,
/// and a pinned summary row. Sorting, filtering and grouping live in the headless
/// <see cref="ResultViewBuilder"/>; this control owns their state and their chrome.
/// </summary>
public sealed class CellGrid : Control
{
    /// <summary>The compact row metrics the result grid and history use.</summary>
    public const double RowHeight = 23;
    private const double HeaderHeight = 24;
    private const double GroupingStripHeight = 34;
    private const double ChipHeight = 22;
    private const double SummaryHeight = 27;
    private const double SummaryLineHeight = 16;
    private const double Pad = 6;

    /// <summary>The narrowest and widest a column is made to fit its cells, in characters.</summary>
    private const int FewestCharacters = 4;
    private const int MostCharacters = 48;

    /// <summary>How many cells are read to fit a column on a double-click: enough to see what it holds.</summary>
    private const int SampledCells = 200_000;

    /// <summary>How many laid-out texts are kept: some screens' worth, after which they are laid out afresh.</summary>
    private const int KeptTexts = 8192;

    private const double FontSize = 12;
    private const double HeaderLabelSize = 10;
    private const double SummaryTextSize = 10;
    private const double EdgeReach = 4;
    private const double GripWidth = 14;
    private const double ActionWidth = 20;
    private const double BadgeReserve = 34;
    private const double ArrowSize = 8;
    private const double SortArrowRoom = ArrowSize + 6;
    private const double ExpanderWidth = 18;

    /// <summary>How far a group label steps right per grouping level, in the first column.</summary>
    private const double GroupIndent = 12;
    private const double HeaderActionsWidth = 3 * ActionWidth;

    /// <summary>The grouping label column is at least this wide while grouped, as production
    /// widens it, so <c>NAME = VALUE (count)</c> stays readable.</summary>
    private const double GroupLabelWidth = 280;

    /// <summary>Token of the summary row inside the laid-out text cache: SummaryToken, -1, … per line.</summary>
    private const int SummaryToken = 0xFFFE;

    private const int FilterValueLimit = 10_000;

    private static readonly Cursor SizeColumn = new(StandardCursorType.SizeWestEast);

    private static readonly Geometry FilterGlyph = Geometry.Parse("M1,1 L11,1 L7,6 L7,11 L5,9 L5,6 Z");
    private static readonly Geometry PinGlyph = Geometry.Parse("M8,1 L11,1 L9.5,4.5 L9.5,8 L8.5,8 L8.5,11 L7.5,11 L7.5,8 L6.5,8 L6.5,4.5 Z");
    private static readonly Geometry GroupGlyph = Geometry.Parse("M6,1 L11,3.5 L6,6 L1,3.5 Z M1,6 L6,8.5 L11,6 L11,7.5 L6,10 L1,7.5 Z");
    private static readonly Geometry ArrowUpGlyph = Geometry.Parse("M1,8 L6,2 L11,8 Z");
    private static readonly Geometry ArrowDownGlyph = Geometry.Parse("M1,4 L6,10 L11,4 Z");

    private static readonly string[] FilterModes = ["Values"];

    private static readonly (ColumnAggregate Aggregate, string Symbol, string Label)[] AggregateChoices =
    [
        (ColumnAggregate.Sum, "Σ", "Sum"),
        (ColumnAggregate.Average, "μ", "Average"),
        (ColumnAggregate.Count, "#", "Count"),
        (ColumnAggregate.Distinct, "D", "Count distinct"),
        (ColumnAggregate.Min, "min", "Minimum"),
        (ColumnAggregate.Max, "max", "Maximum"),
    ];

    private readonly ScrollBar vertical = new() { Orientation = Orientation.Vertical, AllowAutoHide = true };
    private readonly ScrollBar horizontal = new() { Orientation = Orientation.Horizontal, AllowAutoHide = true };
    private readonly Dictionary<long, FormattedText?> texts = [];

    private ResultTableData? table;
    private readonly ResultViewState state = new();
    private List<ResultGridRow> viewRows = [];
    private string[][] summaryLines = [];
    private int filteredCount;

    /// <summary>The table's columns in the order the person arranged them, before freezing.</summary>
    private readonly List<int> order = [];

    /// <summary>Columns shown nowhere: hidden from the sidebar or the cells' menu, their order and pins kept.</summary>
    private readonly HashSet<int> hidden = [];

    /// <summary>Columns the person pinned, in pinning order; grouping columns pin ahead of these.</summary>
    private readonly List<int> userFrozen = [];

    /// <summary>Every column as displayed: the frozen ones first, then the rest in their order.</summary>
    private int[] displayColumns = [];

    /// <summary>Each table column's display position.</summary>
    private int[] tableToDisplay = [];

    /// <summary>Each frozen column as displayed, ahead of the scrolling ones.</summary>
    private int[] frozenColumns = [];

    /// <summary>Each table column's width, resized by its header's edge.</summary>
    private double[] columnWidths = [];

    /// <summary>Each display position's left edge from the first column's, one past the last column's right.</summary>
    private double[] lefts = [0];

    private double gutter;
    private bool showRowNumbers;
    private bool showHeaderActions = true;
    private bool showTypeBadges = true;
    private double charWidth;
    private Typeface plain = Typeface.Default;
    private Typeface medium = new(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.Medium);
    private Typeface bold = new(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
    private Typeface badgeTypeface = new(Typeface.Default.FontFamily, FontStyle.Normal, FontWeight.Bold);
    private Typeface nullTypeface = new(Typeface.Default.FontFamily, FontStyle.Italic, FontWeight.SemiBold);
    private Vector scroll;
    private bool updatingBars;
    private Palette? palette;
    private (int Row, int Column) caret;
    private (int Row, int Column) anchor;
    private double lastBuildMs;

    /// <summary>A column being sized by its header's edge, by display position, or -1.</summary>
    private int sizing = -1;

    /// <summary>The column whose header the pointer is over, by display position; -1 for none.</summary>
    private int pointed = -1;

    private int headerPressPosition = -1;
    private double headerPressX;
    private double headerPressY;
    private int headerPressClicks;
    private bool headerDragging;
    private double headerDragX;
    private Point headerDragPoint;

    /// <summary>Manual double-click tracking: a hosted grid can see ClickCount reset between clicks.</summary>
    private long lastHeaderPressTicks;
    private Point lastHeaderPressPoint;
    private long lastCellPressTicks;
    private Point lastCellPressPoint;

    /// <summary>A grouping chip being dragged by its level, or -1.</summary>
    private int chipPressLevel = -1;
    private double chipPressX;
    private double chipDragX;
    private bool chipDragging;



    private bool choosing;

    /// <summary>Where the pointer is during a selection drag, and which edge scrolls toward it.</summary>
    private Point dragPoint;
    private int dragScrollX;
    private int dragScrollY;
    private DispatcherTimer? dragScrollTimer;

    /// <summary>The cells a find matched, by display position, and the one it stands on.</summary>
    private HashSet<long> matched = [];
    private long currentMatch = -1;

    private Flyout? filterFlyout;
    private Button? filterAnchor;

    /// <summary>Whether the caret's selection is painted: not on a freshly loaded table, as the
    /// production grid shows no selection until the person picks a cell.</summary>
    private bool showSelection;

    public CellGrid()
    {
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "ResultGrid");
        VisualChildren.Add(vertical);
        VisualChildren.Add(horizontal);
        LogicalChildren.Add(vertical);
        LogicalChildren.Add(horizontal);
        vertical.PropertyChanged += OnScrollBarChanged;
        horizontal.PropertyChanged += OnScrollBarChanged;
        ActualThemeVariantChanged += (_, _) => Restyle();
        ResourcesChanged += (_, _) => FollowFont();
        ContextRequested += (_, e) =>
        {
            if (!UseBuiltInMenu)
            {
                // The host owns the menu and has assigned it to ContextMenu; let it open.
                return;
            }

            ShowMenu(e.TryGetPosition(this, out Point at) ? at : null);
            e.Handled = true;
        };
        FollowFont();
    }

    /// <summary>Raised when the chosen range moves, by the keys, a click or a choice made in code.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised once a rebuilt view (filter, sort, grouping, aggregates) is showing.</summary>
    public event EventHandler? ViewRebuilt;

    /// <summary>Raised when a cell is double-clicked, for the host to open its raw value.</summary>
    public event EventHandler<CellDoubleTappedEventArgs>? CellDoubleTapped;

    /// <summary>Raised when a column header is double-clicked; carries the header text as declared.</summary>
    public event EventHandler<string>? ColumnHeaderDoubleTapped;

    /// <summary>Raised with a line that says what the grid just did, for a host status bar.</summary>
    public event EventHandler<string>? StatusChanged;

    /// <summary>Raised when the grouping levels change — set, dropped onto the grouping area, reordered or removed.</summary>
    public event EventHandler? GroupingChanged;

    /// <summary>Raised after a column filter was applied or cleared, including from the header flyout.</summary>
    public event EventHandler? FilterChanged;

    /// <summary>The table shown; setting one starts a fresh view over it (no sort, filter or grouping).</summary>
    public ResultTableData? Table
    {
        get => table;
        set
        {
            string search = state.SearchText;
            bool contains = state.ContainsSearch;
            state.Aggregates.Clear();
            state.ColumnFilters.Clear();
            state.GroupColumns.Clear();
            state.Expansion.Clear();
            state.SortColumn = -1;
            state.SortDescending = false;
            state.SearchText = search;
            state.ContainsSearch = contains;
            matched = [];
            currentMatch = -1;
            table = value;
            order.Clear();
            hidden.Clear();
            userFrozen.Clear();
            showSelection = false;
            if (table is not null)
            {
                order.AddRange(Enumerable.Range(0, table.ColumnCount));
                columnWidths = new double[table.ColumnCount];
                for (int column = 0; column < table.ColumnCount; column++)
                {
                    columnWidths[column] = table.Columns[column].PlannedWidth();
                }
            }
            else
            {
                columnWidths = [];
            }

            texts.Clear();
            RebuildDisplay();
            RebuildView();
        }
    }

    /// <summary>Replaces the rows while keeping the view state: search, filters, sort, grouping,
    /// expansion, pins and hidden columns. The column schema must match; otherwise the view resets.</summary>
    public void UpdateTable(ResultTableData tableData)
    {
        if (tableData is null)
        {
            Table = null;
            return;
        }

        if (table is null || table.ColumnCount != tableData.ColumnCount)
        {
            Table = tableData;
            return;
        }

        table = tableData;
        var widths = new double[tableData.ColumnCount];
        for (int column = 0; column < widths.Length; column++)
        {
            widths[column] = column < columnWidths.Length && columnWidths[column] > 0
                ? columnWidths[column]
                : tableData.Columns[column].PlannedWidth();
        }

        columnWidths = widths;
        texts.Clear();
        RebuildView();
    }

    /// <summary>The flattened rows currently shown, group headers included.</summary>
    public IReadOnlyList<ResultGridRow> ViewRows => viewRows;

    /// <summary>How many of the table's rows the filters kept, grouped or not.</summary>
    public int FilteredCount => filteredCount;

    /// <summary>How long the last view rebuild took, in milliseconds.</summary>
    public double LastBuildMilliseconds => lastBuildMs;

    /// <summary>A line describing the view: visible and kept rows, groups, filters and selection.</summary>
    public string StatusText
    {
        get
        {
            int leaves = viewRows.Count(static row => !row.IsGroup);
            int groups = viewRows.Count(static row => row.IsGroup);
            string text = $"Visible {leaves:N0} of {filteredCount:N0} rows";
            if (groups > 0)
            {
                text += $" · {groups:N0} groups";
            }

            if (state.ColumnFilters.Count > 0)
            {
                text += $" · {state.ColumnFilters.Count} column filter{(state.ColumnFilters.Count == 1 ? string.Empty : "s")}";
            }

            if (state.GroupColumns.Count > 0)
            {
                text += $" · grouped by {state.GroupColumns.Count} column{(state.GroupColumns.Count == 1 ? string.Empty : "s")}";
            }

            (int top, int left, int bottom, int right) = Chosen;
            int rows = bottom - top + 1;
            int columns = right - left + 1;
            if (showSelection && viewRows.Count > 0 && (rows > 1 || columns > 1))
            {
                text += $" · {rows:N0} × {columns:N0} cells selected";
            }

            return text;
        }
    }

    /// <summary>The search text the view filters by; empty shows every row.</summary>
    public string SearchText
    {
        get => state.SearchText;
        set
        {
            if (state.SearchText == value)
            {
                return;
            }

            state.SearchText = value;
            RebuildView();
        }
    }

    /// <summary>Whether the search matches by containment, or by exact value where this is off.</summary>
    public bool ContainsSearch
    {
        get => state.ContainsSearch;
        set
        {
            if (state.ContainsSearch == value)
            {
                return;
            }

            state.ContainsSearch = value;
            RebuildView();
        }
    }

    /// <summary>The grouping columns in level order, as table column indexes.</summary>
    public IReadOnlyList<int> GroupColumns => state.GroupColumns;

    /// <summary>Whether the grouping area over the header shows: while grouped, and while a header is dragged.</summary>
    private bool ShowGroupingStrip => state.GroupColumns.Count > 0 || headerDragging;

    /// <summary>The grouping area's height in force (0 while it is hidden); the header sits below it.</summary>
    public double GroupingAreaHeight => ShowGroupingStrip ? GroupingStripHeight : 0;

    private double HeaderTop => GroupingAreaHeight;

    /// <summary>The grouping chips' rects in level order, for hosts and tests.</summary>
    public IReadOnlyList<Rect> GroupingChipRects => ComputeChips().Select(static chip => chip.Rect).ToArray();

    /// <summary>The column the view is sorted by, or -1 for the table's order.</summary>
    public int SortColumn => state.SortColumn;

    public bool SortDescending => state.SortDescending;

    /// <summary>The frozen columns as displayed: grouping columns first, then the person's pins, each in its order.</summary>
    public IReadOnlyList<int> FrozenColumns => frozenColumns;

    public int FrozenColumnCount => frozenColumns.Length;

    /// <summary>The columns in the order the person arranged them, before freezing.</summary>
    public IReadOnlyList<int> ColumnOrder => order;

    /// <summary>The row-number gutter is off by default: the production result grid has none.
    /// Turning it on adds a numbered gutter left of the frozen columns.</summary>
    public bool ShowRowNumbers
    {
        get => showRowNumbers;
        set
        {
            if (showRowNumbers == value)
            {
                return;
            }

            showRowNumbers = value;
            RebuildDisplay();
            UpdateScrollBars();
            InvalidateArrange();
            InvalidateVisual();
        }
    }

    /// <summary>Whether a table column is shown: cells, header and summary alike.</summary>
    public bool IsColumnVisible(int tableColumn) =>
        table is not null && tableColumn >= 0 && tableColumn < table.ColumnCount && !hidden.Contains(tableColumn);

    /// <summary>The table columns hidden from the grid, in table order.</summary>
    public IReadOnlyList<int> HiddenColumns => hidden.Order().ToArray();

    /// <summary>Shows or hides a column without changing its order, pin or grouping.</summary>
    public void SetColumnVisible(int tableColumn, bool visible)
    {
        if (table is null || tableColumn < 0 || tableColumn >= table.ColumnCount)
        {
            return;
        }

        bool changed = visible ? hidden.Remove(tableColumn) : hidden.Add(tableColumn);
        if (!changed)
        {
            return;
        }

        RebuildDisplay();
        SetCaretQuiet(ClampCell(caret));
        anchor = ClampCell(anchor);
        scroll = ClampScroll(scroll);
        texts.Clear();
        UpdateScrollBars();
        InvalidateVisual();
    }

    /// <summary>Shows every column, or hides every one (production's sidebar All/None).</summary>
    public void SetAllColumnsVisible(bool visible)
    {
        if (table is null)
        {
            return;
        }

        hidden.Clear();
        if (!visible)
        {
            for (int column = 0; column < table.ColumnCount; column++)
            {
                hidden.Add(column);
            }
        }

        RebuildDisplay();
        SetCaretQuiet(ClampCell(caret));
        anchor = ClampCell(anchor);
        scroll = ClampScroll(scroll);
        texts.Clear();
        UpdateScrollBars();
        InvalidateVisual();
    }

    /// <summary>The per-column filters in force, over formatted cell texts.</summary>
    public IReadOnlyDictionary<int, HashSet<string>> ColumnFilters => state.ColumnFilters;

    /// <summary>The aggregates selected per column, shown in the summary row and group rows.</summary>
    public IReadOnlyDictionary<int, HashSet<ColumnAggregate>> Aggregates => state.Aggregates;

    /// <summary>How many stacked lines the summary strip shows at its tallest column, for hosts
    /// and tests (0 where no aggregate is selected).</summary>
    public int SummaryLineCount => summaryLines.Length == 0 ? 0 : summaryLines.Max(static lines => lines.Length);

    /// <summary>The summary strip's lines for one table column, one per active aggregate.</summary>
    public IReadOnlyList<string> SummaryLines(int tableColumn) =>
        tableColumn >= 0 && tableColumn < summaryLines.Length ? summaryLines[tableColumn] : [];

    /// <summary>The cell chosen, as a display row and display position; the keys move from here.</summary>
    public (int Row, int Column) Caret => caret;

    /// <summary>Where the chosen range started, by display row and position.</summary>
    public (int Row, int Column) Anchor => anchor;

    /// <summary>Whether a range is painted; a freshly loaded table shows none until a cell is picked.</summary>
    public bool HasSelection => showSelection;

    /// <summary>The chosen range's corners, by display row and position.</summary>
    public (int Top, int Left, int Bottom, int Right) Chosen =>
        (Math.Min(anchor.Row, caret.Row), Math.Min(anchor.Column, caret.Column),
         Math.Max(anchor.Row, caret.Row), Math.Max(anchor.Column, caret.Column));

    public int SelectedCellCount
    {
        get
        {
            if (!showSelection || viewRows.Count == 0)
            {
                return 0;
            }

            (int top, int left, int bottom, int right) = Chosen;
            return (bottom - top + 1) * (right - left + 1);
        }
    }

    public Vector ScrollOffset => scroll;

    /// <summary>The last text this grid put on the clipboard, kept for hosts and tests alike.</summary>
    public string? LastCopiedText { get; private set; }

    /// <summary>Chooses a range by display row and position, from one corner to the other, and scrolls to its end.</summary>
    public void Choose((int Row, int Column) from, (int Row, int Column) to)
    {
        anchor = ClampCell(from);
        SetCaret(ClampCell(to));
        Reveal(caret);
        InvalidateVisual();
    }

    public void ScrollTo(Vector offset)
    {
        Vector clamped = ClampScroll(offset);
        if (clamped == scroll)
        {
            return;
        }

        scroll = clamped;
        UpdateScrollBars();
        InvalidateVisual();
    }

    /// <summary>Scrolls a table column's left edge into view, keeping the vertical offset.</summary>
    public void ScrollToColumn(int tableColumn)
    {
        int position = DisplayPositionOf(tableColumn);
        if (position < 0)
        {
            return;
        }

        ScrollTo(new Vector(Math.Max(0, lefts[position]), scroll.Y));
    }

    /// <summary>Drops the painted range without moving the caret, as a fresh table does.</summary>
    public void ClearSelection()
    {
        if (!showSelection)
        {
            return;
        }

        showSelection = false;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>The display position a table column is shown at.</summary>
    public int DisplayPositionOf(int tableColumn) =>
        tableColumn >= 0 && tableColumn < tableToDisplay.Length ? tableToDisplay[tableColumn] : -1;

    /// <summary>The table column shown at a display position.</summary>
    public int TableColumnAt(int displayPosition) =>
        displayPosition >= 0 && displayPosition < displayColumns.Length ? displayColumns[displayPosition] : -1;

    /// <summary>The value at a display row and position: a leaf's field, a group header's aggregate
    /// text, or its label at the grouping column; null beyond the view.</summary>
    public object? ValueAt(int row, int displayPosition)
    {
        if (row < 0 || row >= viewRows.Count || displayPosition < 0 || displayPosition >= displayColumns.Length)
        {
            return null;
        }

        ResultGridRow shown = viewRows[row];
        int column = displayColumns[displayPosition];
        if (shown.IsGroup)
        {
            return displayPosition == 0 ? shown.Label : shown.AggregateTexts?[column];
        }

        return shown.Values is { } values && column < values.Length ? values[column] : null;
    }

    /// <summary>The formatted text at a display row and position, as shown and copied.</summary>
    public string TextAt(int row, int displayPosition)
    {
        if (table is null || row < 0 || row >= viewRows.Count || displayPosition < 0 || displayPosition >= displayColumns.Length)
        {
            return string.Empty;
        }

        ResultGridRow shown = viewRows[row];
        int column = displayColumns[displayPosition];
        if (shown.IsGroup)
        {
            return displayPosition == 0 ? shown.Label : shown.AggregateTexts?[column] ?? string.Empty;
        }

        return table.Columns[column].Format(ValueAt(row, displayPosition));
    }

    /// <summary>Groups by the given table columns (in level order) from the top level down.</summary>
    public void SetGroupColumns(IEnumerable<int> columns)
    {
        var wanted = columns.Where(c => table is not null && c >= 0 && c < table.ColumnCount).Distinct().ToList();
        if (wanted.SequenceEqual(state.GroupColumns))
        {
            return;
        }

        state.GroupColumns.Clear();
        state.GroupColumns.AddRange(wanted);
        state.Expansion.Clear();
        foreach (int column in wanted)
        {
            if (columnWidths[column] < GroupLabelWidth)
            {
                columnWidths[column] = GroupLabelWidth;
            }
        }

        RebuildView();
        GroupingChanged?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, wanted.Count == 0
            ? "grouping cleared"
            : $"grouped by {string.Join(", ", wanted.Select(c => table!.Columns[c].Header))}");
    }

    /// <summary>Groups by a column dropped on the grouping area: appended as the last level
    /// where absent, moved to the last level where already grouping.</summary>
    private void AddGroupLevel(int tableColumn)
    {
        int level = state.GroupColumns.IndexOf(tableColumn);
        if (level >= 0)
        {
            ReorderGroupLevel(level, state.GroupColumns.Count - 1);
            return;
        }

        SetGroupColumns([.. state.GroupColumns, tableColumn]);
    }

    /// <summary>Moves one grouping level to a new level position, the expansion starting afresh.</summary>
    private void ReorderGroupLevel(int fromLevel, int toLevel)
    {
        if (fromLevel < 0 || fromLevel >= state.GroupColumns.Count)
        {
            return;
        }

        toLevel = Math.Clamp(toLevel, 0, state.GroupColumns.Count - 1);
        if (toLevel == fromLevel)
        {
            return;
        }

        int column = state.GroupColumns[fromLevel];
        state.GroupColumns.RemoveAt(fromLevel);
        state.GroupColumns.Insert(toLevel, column);
        state.Expansion.Clear();
        RebuildView();
        GroupingChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Toggles one column as a grouping level: added last where absent, removed where present.</summary>
    public void ToggleGrouping(int tableColumn)
    {
        var columns = new List<int>(state.GroupColumns);
        if (!columns.Remove(tableColumn))
        {
            columns.Add(tableColumn);
        }

        SetGroupColumns(columns);
    }

    public void ExpandAllGroups()
    {
        // A level's children exist only after their parent opens, so open a level per pass.
        bool opened;
        do
        {
            opened = false;
            foreach (ResultGridRow row in viewRows)
            {
                if (row.IsGroup && !row.IsExpanded)
                {
                    state.Expansion[row.GroupKey] = true;
                    opened = true;
                }
            }

            if (opened)
            {
                RebuildView();
            }
        }
        while (opened);
    }

    public void CollapseAllGroups()
    {
        state.Expansion.Clear();
        RebuildView();
    }

    /// <summary>Pins a column at the frozen split, or unpins it where the person pinned it.
    /// A grouping column stays frozen while it groups, pinned ahead of the person's own.</summary>
    public void ToggleFrozen(int tableColumn)
    {
        if (userFrozen.Remove(tableColumn))
        {
            RebuildDisplay();
            InvalidateVisual();
            return;
        }

        if (state.GroupColumns.Contains(tableColumn))
        {
            return;
        }

        userFrozen.Add(tableColumn);
        RebuildDisplay();
        InvalidateVisual();
    }

    /// <summary>
    /// Moves a column to a new display position. A frozen column moves within the frozen pane —
    /// a grouping column among the grouping levels, a person's pin among the pins — and a pin
    /// dropped past the pane into the scrolling columns comes unpinned there; a grouping column
    /// dropped past the pane takes the last grouping level, staying frozen ahead of the rest.
    /// </summary>
    public void MoveColumn(int tableColumn, int toDisplayPosition)
    {
        if (toDisplayPosition < 0 || toDisplayPosition >= displayColumns.Length)
        {
            return;
        }

        int groupLevel = state.GroupColumns.IndexOf(tableColumn);
        if (groupLevel >= 0)
        {
            ReorderGroupLevel(groupLevel, Math.Clamp(toDisplayPosition, 0, state.GroupColumns.Count - 1));
            return;
        }

        if (userFrozen.Contains(tableColumn))
        {
            if (toDisplayPosition >= FrozenColumnCount)
            {
                // Dropped into the scrolling columns: unpin it there.
                userFrozen.Remove(tableColumn);
                RebuildDisplay();
                MoveColumn(tableColumn, Math.Clamp(toDisplayPosition, 0, displayColumns.Length - 1));
                return;
            }

            int pinIndex = userFrozen.IndexOf(tableColumn);
            int targetPin = Math.Clamp(toDisplayPosition - state.GroupColumns.Count, 0, userFrozen.Count - 1);
            if (targetPin == pinIndex)
            {
                return;
            }

            userFrozen.RemoveAt(pinIndex);
            userFrozen.Insert(targetPin, tableColumn);
            RebuildDisplay();
            InvalidateVisual();
            return;
        }

        var wanted = displayColumns.ToList();
        if (!wanted.Remove(tableColumn))
        {
            return;
        }

        wanted.Insert(Math.Min(toDisplayPosition, wanted.Count), tableColumn);
        order.Clear();
        order.AddRange(wanted);
        RebuildDisplay();
        InvalidateVisual();
    }

    /// <summary>Sets or clears one aggregate of a column; the summary row and group rows follow.</summary>
    public void SetAggregate(int tableColumn, ColumnAggregate aggregate, bool enabled)
    {
        if (enabled)
        {
            if (!state.Aggregates.TryGetValue(tableColumn, out var wanted))
            {
                wanted = [];
                state.Aggregates[tableColumn] = wanted;
            }

            wanted.Add(aggregate);
        }
        else if (state.Aggregates.TryGetValue(tableColumn, out var wanted))
        {
            wanted.Remove(aggregate);
            if (wanted.Count == 0)
            {
                state.Aggregates.Remove(tableColumn);
            }
        }

        RebuildView();
    }

    /// <summary>Sets one column's distinct-value filter over formatted texts, or clears it with null.</summary>
    public void SetColumnFilter(int tableColumn, IEnumerable<string>? formattedValues)
    {
        if (formattedValues is null)
        {
            state.ColumnFilters.Remove(tableColumn);
        }
        else
        {
            state.ColumnFilters[tableColumn] = new HashSet<string>(formattedValues, StringComparer.Ordinal);
        }

        RebuildView();
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearFilters()
    {
        if (state.ColumnFilters.Count == 0)
        {
            return;
        }

        state.ColumnFilters.Clear();
        RebuildView();
        FilterChanged?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, "filters cleared");
    }

    /// <summary>Sorts by a column, ascending or descending; clicking the sorted column reverses it.</summary>
    public void SortBy(int tableColumn, bool? descending = null)
    {
        if (table is null || tableColumn < 0 || tableColumn >= table.ColumnCount)
        {
            return;
        }

        if (state.SortColumn == tableColumn && descending is null)
        {
            state.SortDescending = !state.SortDescending;
        }
        else
        {
            state.SortColumn = tableColumn;
            state.SortDescending = descending ?? false;
        }

        RebuildView();
        StatusChanged?.Invoke(this, $"sorted by {table.Columns[tableColumn].Header} {(state.SortDescending ? "descending" : "ascending")}");
    }

    /// <summary>Every shown cell whose formatted text matches, by display row and position.</summary>
    public IReadOnlyList<(int Row, int Column)> FindMatches(string text, bool contains = true)
    {
        var found = new List<(int, int)>();
        if (table is null || string.IsNullOrWhiteSpace(text))
        {
            return found;
        }

        string query = text.Trim();
        for (int row = 0; row < viewRows.Count; row++)
        {
            // Production's find walks data rows only: a group header is chrome, not a match.
            if (viewRows[row].IsGroup)
            {
                continue;
            }

            for (int position = 0; position < displayColumns.Length; position++)
            {
                string shown = TextAt(row, position);
                bool hit = contains
                    ? shown.Contains(query, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(shown, query, StringComparison.OrdinalIgnoreCase);
                if (hit)
                {
                    found.Add((row, position));
                }
            }
        }

        return found;
    }

    /// <summary>Marks the cells a find matched, the one at <paramref name="current"/> marked stronger.</summary>
    public void SetMatches(IReadOnlyList<(int Row, int Column)> matches, int current)
    {
        matched = [.. matches.Select(Spot)];
        currentMatch = current >= 0 && current < matches.Count ? Spot(matches[current]) : -1;
        InvalidateVisual();
    }

    public void ClearMatches()
    {
        matched = [];
        currentMatch = -1;
        InvalidateVisual();
    }

    private static long Spot((int Row, int Column) cell) => ((long)cell.Row << 32) | (uint)cell.Column;

    private void SetCaret((int Row, int Column) cell)
    {
        showSelection = true;
        if (caret == cell)
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        caret = cell;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private (int Row, int Column) ClampCell((int Row, int Column) cell) => (
        Math.Clamp(cell.Row, 0, Math.Max(0, viewRows.Count - 1)),
        Math.Clamp(cell.Column, 0, Math.Max(0, displayColumns.Length - 1)));

    /// <summary>Rebuilds the flattened view from the state and lays the grid out around it.</summary>
    private void RebuildView()
    {
        var stopwatch = Stopwatch.StartNew();
        if (table is null)
        {
            viewRows = [];
            summaryLines = [];
            filteredCount = 0;
        }
        else
        {
            ResultBuildResult built = ResultViewBuilder.Build(table, state);
            viewRows = built.Rows;
            summaryLines = built.SummaryTexts.Select(static lines => lines.ToArray()).ToArray();
            filteredCount = built.FilteredCount;
        }

        stopwatch.Stop();
        lastBuildMs = stopwatch.Elapsed.TotalMilliseconds;
        RebuildDisplay();
        texts.Clear();
        matched = [];
        currentMatch = -1;
        // A rebuild sorts, filters or regroups the rows, so the old display range no longer names
        // the same cells; production clears the selection when its model is rebuilt.
        showSelection = false;
        SetCaretQuiet(ClampCell(caret));
        anchor = ClampCell(anchor);
        scroll = ClampScroll(scroll);
        UpdateScrollBars();
        InvalidateArrange();
        InvalidateVisual();
        ViewRebuilt?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, StatusText);
    }

    private void SetCaretQuiet((int Row, int Column) cell)
    {
        if (caret == cell)
        {
            return;
        }

        caret = cell;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool HasSummary => summaryLines.Any(static lines => lines.Length > 0);

    /// <summary>The summary strip's height: one 16 px line per aggregate, production's 27 px minimum.</summary>
    private double SummaryRowHeight =>
        HasSummary ? Math.Max(SummaryHeight, summaryLines.Max(static lines => lines.Length) * SummaryLineHeight + 4) : 0;

    /// <summary>Recomputes the display order (frozen first), each column's place, and the gutter.</summary>
    private void RebuildDisplay()
    {
        if (table is null)
        {
            displayColumns = [];
            tableToDisplay = [];
            frozenColumns = [];
            lefts = [0];
            return;
        }

        var frozen = new List<int>();
        foreach (int column in state.GroupColumns)
        {
            if (!frozen.Contains(column))
            {
                frozen.Add(column);
            }
        }

        foreach (int column in userFrozen)
        {
            if (!frozen.Contains(column))
            {
                frozen.Add(column);
            }
        }

        frozenColumns = [.. frozen.Where(column => !hidden.Contains(column))];
        displayColumns = [.. frozenColumns, .. order.Where(column => !frozen.Contains(column) && !hidden.Contains(column))];
        tableToDisplay = new int[table.ColumnCount];
        Array.Fill(tableToDisplay, -1);
        for (int position = 0; position < displayColumns.Length; position++)
        {
            tableToDisplay[displayColumns[position]] = position;
        }

        Place();
        texts.Clear();
        int last = table.RowCount > 0 ? table.RowCount : 1;
        gutter = showRowNumbers
            ? Math.Max(3, last.ToString(CultureInfo.InvariantCulture).Length) * charWidth + 2 * Pad
            : 0;
    }

    private void Place()
    {
        lefts = new double[displayColumns.Length + 1];
        for (int position = 0; position < displayColumns.Length; position++)
        {
            lefts[position + 1] = lefts[position] + columnWidths[displayColumns[position]];
        }
    }

    /// <summary>The frozen columns' combined width; the scrolling columns begin after it.</summary>
    public double FrozenWidth => lefts[Math.Min(FrozenColumnCount, lefts.Length - 1)];

    /// <summary>The row-number gutter's width.</summary>
    public double GutterWidth => gutter;

    /// <summary>A table column's current width, resized by its header's edge.</summary>
    public double ColumnWidth(int tableColumn) =>
        tableColumn >= 0 && tableColumn < columnWidths.Length ? columnWidths[tableColumn] : 0;

    /// <summary>Sets a table column's width after the table was applied. Hosts use it for compact
    /// layouts that do not want the type-based planned widths, such as the history list.</summary>
    public void SetColumnWidth(int tableColumn, double width)
    {
        if (table is null || tableColumn < 0 || tableColumn >= columnWidths.Length)
        {
            return;
        }

        columnWidths[tableColumn] = Math.Max(charWidth * 2 + Pad, width);
        texts.Clear();
        Place();
        scroll = ClampScroll(scroll);
        UpdateScrollBars();
        InvalidateVisual();
    }

    private double ContentWidth => lefts[^1];

    private double ContentHeight => viewRows.Count * RowHeight;

    /// <summary>The cells' area: the control less its header, summary row and scroll bars.</summary>
    private Rect Body
    {
        get
        {
            double right = Bounds.Width - (vertical.IsVisible ? vertical.DesiredSize.Width : 0);
            double bottom = Bounds.Height
                - (horizontal.IsVisible ? horizontal.DesiredSize.Height : 0)
                - SummaryRowHeight;
            return new Rect(gutter, HeaderTop + HeaderHeight, Math.Max(0, right - gutter), Math.Max(0, bottom - (HeaderTop + HeaderHeight)));
        }
    }

    private Vector ClampScroll(Vector offset)
    {
        Rect body = Body;
        return new Vector(
            Math.Clamp(offset.X, 0, Math.Max(0, ContentWidth - body.Width)),
            Math.Clamp(offset.Y, 0, Math.Max(0, ContentHeight - body.Height)));
    }

    /// <summary>Scrolls as little as shows a whole cell.</summary>
    private void Reveal((int Row, int Column) cell)
    {
        if (displayColumns.Length == 0)
        {
            return;
        }

        Rect body = Body;
        double top = cell.Row * RowHeight;
        double y = top < scroll.Y ? top : top + RowHeight > scroll.Y + body.Height ? top + RowHeight - body.Height : scroll.Y;
        double x = scroll.X;
        if (cell.Column >= FrozenColumnCount)
        {
            double frozen = FrozenWidth;
            double scrolledWidth = Math.Max(0, body.Width - frozen);
            double left = lefts[cell.Column] - frozen;
            double right = lefts[cell.Column + 1] - frozen;
            x = left < scroll.X || right - left > scrolledWidth ? left : right > scroll.X + scrolledWidth ? right - scrolledWidth : scroll.X;
        }

        ScrollTo(new Vector(x, y));
    }

    private void Resize(int displayPosition, double width)
    {
        int column = displayColumns[displayPosition];
        columnWidths[column] = Math.Max(charWidth * 2 + Pad, width);
        texts.Clear();
        Place();
        scroll = ClampScroll(scroll);
        UpdateScrollBars();
        InvalidateVisual();
    }

    private double FittedWidth(int tableColumn)
    {
        if (table is null)
        {
            return 0;
        }

        ResultColumn definition = table.Columns[tableColumn];
        double title = Math.Min(definition.Header.Length, MostCharacters) * charWidth
            + GripWidth + BadgeReserve + HeaderActionsWidth + SortArrowRoom;
        int longest = 0;
        int rows = Math.Min(table.RowCount, Math.Max(50, SampledCells / Math.Max(1, table.ColumnCount)));
        for (int row = 0; row < rows && longest < MostCharacters; row++)
        {
            longest = Math.Max(longest, definition.Format(table.ValueAt(row, tableColumn)).Length);
        }

        return Math.Max(Math.Clamp(longest, FewestCharacters, MostCharacters) * charWidth, title) + 2 * Pad;
    }

    /// <summary>The column whose span holds a content x measured from the first column's left edge.</summary>
    private int ColumnAtContent(double x)
    {
        int position = FirstAfter(lefts, x) - 1;
        return Math.Clamp(position, 0, Math.Max(0, displayColumns.Length - 1));
    }

    private static int FirstAfter(double[] sorted, double x)
    {
        int low = 0;
        int high = sorted.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (sorted[middle] <= x)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>The display position under a point's x, the frozen split held in place.</summary>
    private int DisplayColumnAt(double x)
    {
        if (displayColumns.Length == 0 || x < gutter)
        {
            return -1;
        }

        double offset = x - gutter;
        double frozen = FrozenWidth;
        double effective = offset <= frozen ? offset : offset - frozen + scroll.X + frozen;
        int position = ColumnAtContent(effective);
        if (offset <= frozen && position >= FrozenColumnCount)
        {
            position = Math.Max(0, FrozenColumnCount - 1);
        }

        return position;
    }

    /// <summary>A display position's left edge on screen.</summary>
    private double DisplayX(int displayPosition) =>
        displayPosition < FrozenColumnCount
            ? gutter + lefts[displayPosition]
            : gutter + lefts[displayPosition] - scroll.X;

    private (int Row, int Column) CellAt(Point at)
    {
        int row = (int)Math.Floor((at.Y - HeaderTop - HeaderHeight + scroll.Y) / RowHeight);
        int position = DisplayColumnAt(at.X);
        return ClampCell((row, position < 0 ? 0 : position));
    }

    /// <summary>A header's right edge near a point on the header, the position it sizes; -1 for none.</summary>
    private int EdgeAt(Point at)
    {
        if (table is null || displayColumns.Length == 0 || at.Y < HeaderTop || at.Y >= HeaderTop + HeaderHeight || at.X < gutter)
        {
            return -1;
        }

        int position = DisplayColumnAt(at.X);
        if (position < 0)
        {
            return -1;
        }

        int column = displayColumns[position];
        double right = DisplayX(position) + columnWidths[column];
        if (Math.Abs(right - at.X) <= EdgeReach)
        {
            return position;
        }

        return position > 0 && Math.Abs(DisplayX(position) - at.X) <= EdgeReach ? position - 1 : -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPoint point = e.GetCurrentPoint(this);
        if (table is not null && point.Properties.IsRightButtonPressed)
        {
            ChooseUnder(point.Position);
            return;
        }

        if (table is null || !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        e.Handled = true;
        Point at = point.Position;

        if (at.Y < GroupingAreaHeight)
        {
            StripPress(at, e);
            return;
        }

        if (at.Y >= HeaderTop && at.Y < HeaderTop + HeaderHeight && at.X >= gutter && displayColumns.Length > 0)
        {
            int position = DisplayColumnAt(at.X);
            if (position < 0)
            {
                return;
            }

            int tableColumn = displayColumns[position];
            double right = DisplayX(position) + columnWidths[tableColumn];
            if (EdgeAt(at) is int edge and >= 0)
            {
                if (e.ClickCount == 2)
                {
                    columnWidths[displayColumns[edge]] = FittedWidth(displayColumns[edge]);
                    texts.Clear();
                    Place();
                    scroll = ClampScroll(scroll);
                    UpdateScrollBars();
                    InvalidateVisual();
                    return;
                }

                sizing = edge;
                e.Pointer.Capture(this);
                return;
            }

            double fromRight = right - at.X;
            if (ActionsWidth > 0 && fromRight <= ActionsWidth)
            {
                if (fromRight <= ActionWidth)
                {
                    ToggleGrouping(tableColumn);
                }
                else if (fromRight <= 2 * ActionWidth)
                {
                    OpenColumnFilter(tableColumn, HeaderRectOf(position));
                }
                else
                {
                    ToggleFrozen(tableColumn);
                }

                return;
            }

            headerPressPosition = position;
            headerPressX = at.X;
            headerPressY = at.Y;
            headerPressClicks = DoubleClickCount(e.ClickCount, at, ref lastHeaderPressTicks, ref lastHeaderPressPoint);
            headerDragging = false;
            headerDragX = at.X;
            headerDragPoint = at;
            e.Pointer.Capture(this);
            return;
        }

        if (at.Y >= HeaderTop && at.Y < HeaderTop + HeaderHeight)
        {
            SelectEverything();
            return;
        }

        if (viewRows.Count == 0 || displayColumns.Length == 0)
        {
            return;
        }

        (int row, int column) = CellAt(at);
        bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (at.X < gutter)
        {
            anchor = extend ? (anchor.Row, 0) : (row, 0);
            SetCaret((row, displayColumns.Length - 1));
        }
        else
        {
            int clicks = DoubleClickCount(e.ClickCount, at, ref lastCellPressTicks, ref lastCellPressPoint);
            SetCaret((row, column));
            if (!extend)
            {
                anchor = caret;
            }

            ResultGridRow shown = viewRows[row];
            if (shown.IsGroup && column == 0)
            {
                double expanderX = DisplayX(0) + 4 + (shown.Level * GroupIndent);
                if (at.X >= expanderX && at.X < expanderX + ExpanderWidth)
                {
                    ToggleGroup(row);
                    return;
                }

                // Production's group label double-click folds the group, as its expander does.
                if (clicks == 2)
                {
                    ToggleGroup(row);
                    return;
                }
            }

            if (clicks == 2)
            {
                CellDoubleTapped?.Invoke(this, new CellDoubleTappedEventArgs(
                    row, displayColumns[column], ValueAt(row, column), shown.SourceIndex));
                return;
            }

            choosing = true;
            e.Pointer.Capture(this);
        }

        InvalidateVisual();
    }

    private void SelectEverything()
    {
        if (viewRows.Count == 0 || displayColumns.Length == 0)
        {
            return;
        }

        anchor = (0, 0);
        SetCaret((viewRows.Count - 1, displayColumns.Length - 1));
        InvalidateVisual();
    }

    /// <summary>The grouping chips' layout rects in level order, after the area's label.</summary>
    /// <summary>A grouping chip's rectangle inside the strip, for hosts and tests that drive it.</summary>
    public Rect GroupChipBounds(int level)
    {
        foreach ((Rect rect, int index) in ComputeChips())
        {
            if (index == level)
            {
                return rect;
            }
        }

        return default;
    }

    private List<(Rect Rect, int Level)> ComputeChips()
    {
        var chips = new List<(Rect, int)>();
        if (table is null || state.GroupColumns.Count == 0)
        {
            return chips;
        }

        var label = new FormattedText("GROUP BY", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold, 10, Brushes.Black);
        var grip = new FormattedText("⠿", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, 12, Brushes.Black);
        var cross = new FormattedText("×", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, 12, Brushes.Black);
        double x = Pad + label.WidthIncludingTrailingWhitespace + 8;
        for (int level = 0; level < state.GroupColumns.Count; level++)
        {
            var face = new FormattedText(table.Columns[state.GroupColumns[level]].Header,
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, 11, Brushes.Black);
            double width = 5 + grip.WidthIncludingTrailingWhitespace + 5 + face.WidthIncludingTrailingWhitespace
                + 5 + cross.WidthIncludingTrailingWhitespace + 5 + 2;
            chips.Add((new Rect(x, (GroupingStripHeight - ChipHeight) / 2, width, ChipHeight), level));
            x += width + 4;
        }

        return chips;
    }

    /// <summary>A press in the grouping area: a chip's × removes its level, its body begins a chip drag.</summary>
    private void StripPress(Point at, PointerPressedEventArgs e)
    {
        if (state.GroupColumns.Count > 0 && at.X >= Bounds.Width - 56)
        {
            SetGroupColumns([]);
            return;
        }

        foreach ((Rect rect, int level) in ComputeChips())
        {
            if (!rect.Contains(at))
            {
                continue;
            }

            if (at.X >= rect.Right - 18)
            {
                SetGroupColumns(state.GroupColumns.Where((_, index) => index != level).ToList());
            }
            else
            {
                chipPressLevel = level;
                chipPressX = at.X;
                chipDragX = at.X;
                chipDragging = false;
                e.Pointer.Capture(this);
            }

            return;
        }
    }

    private void ToggleGroup(int row)
    {
        ResultGridRow shown = viewRows[row];
        if (!shown.IsGroup)
        {
            return;
        }

        state.Expansion[shown.GroupKey] = !shown.IsExpanded;
        RebuildView();
    }

    /// <summary>A right-click's cell chosen, unless it falls among the cells chosen already.</summary>
    private void ChooseUnder(Point at)
    {
        Focus();
        if (table is null || viewRows.Count == 0 || displayColumns.Length == 0 || at.X < gutter || at.Y < HeaderTop + HeaderHeight)
        {
            return;
        }

        (int row, int column) = CellAt(at);
        (int top, int left, int bottom, int right) = Chosen;
        if (row < top || row > bottom || column < left || column > right)
        {
            anchor = (row, column);
            SetCaret(anchor);
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point at = e.GetPosition(this);
        if (sizing >= 0)
        {
            double width = at.X - gutter + (sizing >= FrozenColumnCount ? scroll.X : 0) - lefts[sizing];
            Resize(sizing, width);
            return;
        }

        if (chipPressLevel >= 0)
        {
            if (!chipDragging && Math.Abs(at.X - chipPressX) > 4)
            {
                chipDragging = true;
            }

            if (chipDragging)
            {
                chipDragX = at.X;
                InvalidateVisual();
            }

            return;
        }

        if (headerPressPosition >= 0)
        {
            // Production starts the drag on either axis, so pulling a header straight up onto
            // the grouping area shows its ghost too.
            if (!headerDragging && (Math.Abs(at.X - headerPressX) > 4 || Math.Abs(at.Y - headerPressY) > 4))
            {
                headerDragging = true;
            }

            if (headerDragging)
            {
                headerDragX = at.X;
                headerDragPoint = at;
                InvalidateVisual();
            }

            return;
        }

        if (choosing)
        {
            dragPoint = at;
            SetCaret(CellAt(at));
            UpdateDragScroll(at);
            InvalidateVisual();
            return;
        }

        Cursor = EdgeAt(at) >= 0 ? SizeColumn : null;
        PointHeader(table is not null && at.Y >= HeaderTop && at.Y < HeaderTop + HeaderHeight && at.X >= gutter ? DisplayColumnAt(at.X) : -1);
    }

    /// <summary>Combines the platform click count with our own time/distance test.</summary>
    private static int DoubleClickCount(int reported, Point at, ref long ticks, ref Point last)
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = ticks == 0
            ? double.MaxValue
            : (now - ticks) * 1000.0 / Stopwatch.Frequency;
        bool near = Math.Abs(at.X - last.X) < 4 && Math.Abs(at.Y - last.Y) < 4;
        ticks = now;
        last = at;
        return reported < 2 && elapsed < 1500 && near ? 2 : reported;
    }

    /// <summary>The header the pointer is over, whose sort arrow then shows; -1 for none.</summary>
    private void PointHeader(int position)
    {
        if (pointed == position)
        {
            return;
        }

        pointed = position;
        InvalidateVisual();
    }

    /// <summary>Starts or stops the edge auto-scroll that keeps a selection drag growing.</summary>
    private void UpdateDragScroll(Point at)
    {
        int x = at.X >= Bounds.Width - 2 ? 1 : at.X < gutter + 2 ? -1 : 0;
        int y = at.Y >= Bounds.Height - 2
            ? 1
            : at.Y < HeaderTop + HeaderHeight + 2 ? -1 : 0;
        if (x == 0 && y == 0)
        {
            StopDragScroll();
            return;
        }

        dragScrollX = x;
        dragScrollY = y;
        if (dragScrollTimer is null)
        {
            dragScrollTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(30),
                DispatcherPriority.Input,
                OnDragScrollTimerTick);
        }

        if (!dragScrollTimer.IsEnabled)
        {
            dragScrollTimer.Start();
        }
    }

    private void StopDragScroll()
    {
        dragScrollTimer?.Stop();
        dragScrollX = 0;
        dragScrollY = 0;
    }

    private void OnDragScrollTimerTick(object? sender, EventArgs e)
    {
        if (!choosing || (dragScrollX == 0 && dragScrollY == 0))
        {
            StopDragScroll();
            return;
        }

        Vector before = scroll;
        ScrollTo(new Vector(
            Math.Max(0, scroll.X + (dragScrollX * 24)),
            Math.Max(0, scroll.Y + (dragScrollY * RowHeight))));
        if (scroll == before)
        {
            return;
        }

        SetCaret(CellAt(dragPoint));
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopDragScroll();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        PointHeader(-1);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        sizing = -1;
        choosing = false;
        StopDragScroll();
        if (chipPressLevel >= 0)
        {
            if (chipDragging)
            {
                int target = 0;
                foreach ((Rect rect, int level) in ComputeChips())
                {
                    if (level != chipPressLevel && chipDragX > rect.X + rect.Width / 2)
                    {
                        target++;
                    }
                }

                ReorderGroupLevel(chipPressLevel, target);
            }

            chipPressLevel = -1;
            chipDragging = false;
        }

        if (headerPressPosition >= 0)
        {
            int position = headerPressPosition;
            int column = displayColumns[position];
            if (headerDragging)
            {
                Point release = e.GetPosition(this);
                if (release.Y < GroupingAreaHeight && release.Y < headerPressY - 4)
                {
                    // Dropped on the grouping area: group by this column instead of moving it.
                    AddGroupLevel(column);
                }
                else
                {
                    int target = DisplayColumnAt(headerDragX);
                    if (target >= 0)
                    {
                        double middle = DisplayX(target) + columnWidths[displayColumns[target]] / 2;
                        if (headerDragX > middle)
                        {
                            target++;
                        }

                        MoveColumn(column, Math.Clamp(target, 0, displayColumns.Length - 1));
                    }
                }
            }
            else if (headerPressClicks == 2)
            {
                ColumnHeaderDoubleTapped?.Invoke(this, table!.Columns[column].Header);
            }
            else
            {
                SortBy(column);
            }

            headerPressPosition = -1;
            headerDragging = false;
        }

        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Vector delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Delta.X == 0 ? new Vector(e.Delta.Y, 0) : e.Delta;
        ScrollTo(scroll - new Vector(delta.X * charWidth * 8, delta.Y * RowHeight * 3));
        e.Handled = true;
    }

    private static bool IsCommand(KeyEventArgs e) =>
        e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (table is null || viewRows.Count == 0 || displayColumns.Length == 0)
        {
            return;
        }

        bool command = IsCommand(e);
        bool far = command;
        bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        int page = Math.Max(1, (int)(Body.Height / RowHeight) - 1);
        int lastRow = viewRows.Count - 1;
        int lastColumn = displayColumns.Length - 1;
        (int Row, int Column)? to = e.Key switch
        {
            Key.C when command => null,
            Key.A when command => null,
            Key.Up => (far ? 0 : caret.Row - 1, caret.Column),
            Key.Down => (far ? lastRow : caret.Row + 1, caret.Column),
            Key.Left => (caret.Row, far ? 0 : caret.Column - 1),
            Key.Right => (caret.Row, far ? lastColumn : caret.Column + 1),
            Key.Tab => (caret.Row, caret.Column + (extend ? -1 : 1)),
            Key.PageUp => (caret.Row - page, caret.Column),
            Key.PageDown => (caret.Row + page, caret.Column),
            Key.Home => far ? (0, 0) : (caret.Row, 0),
            Key.End => far ? (lastRow, lastColumn) : (caret.Row, lastColumn),
            _ => null,
        };
        if (e.Key is Key.C && command)
        {
            CopySelection(includeHeaders: false);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.A && command)
        {
            SelectEverything();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && matched.Count > 0)
        {
            ClearMatches();
            e.Handled = true;
            return;
        }

        if (to is not { } cell)
        {
            return;
        }

        SetCaret(ClampCell(cell));
        if (!extend || e.Key == Key.Tab)
        {
            anchor = caret;
        }

        Reveal(caret);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    /// <summary>The cells' menu: copy in its formats, the whole grid, grouping, pinning, filters and summaries.</summary>
    private void ShowMenu(Point? at)
    {
        if (table is null)
        {
            return;
        }

        int position = at is { } pointer && pointer.X >= gutter && pointer.Y >= HeaderTop && pointer.Y < HeaderTop + HeaderHeight
            ? DisplayColumnAt(pointer.X)
            : caret.Column;
        int column = position >= 0 ? displayColumns[position] : -1;
        bool hasCells = viewRows.Count > 0 && displayColumns.Length > 0;
        var menu = new ContextMenu { PlacementTarget = this };

        void Add(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add("Copy selection", () => CopySelection(includeHeaders: false), hasCells);
        Add("Copy selection with headers", () => CopySelection(includeHeaders: true), hasCells);
        Add("Copy cell value", () => Copy(TextAt(caret.Row, caret.Column)), hasCells);
        if (column >= 0)
        {
            Add("Copy column name", () => Copy(table.Columns[column].Header));
        }

        Add("Copy as CSV", () => Copy(CsvText(includeHeaders: true)), hasCells);
        Add("Copy as JSON", () => Copy(JsonText()), hasCells);
        menu.Items.Add(new Separator());
        Add("Select all", SelectEverything, hasCells);
        if (state.GroupColumns.Count > 0)
        {
            menu.Items.Add(new Separator());
            Add("Expand all groups", ExpandAllGroups);
            Add("Collapse all groups", CollapseAllGroups);
            Add(state.GroupColumns.Contains(column) ? "Ungroup this column" : "Group by this column",
                () => ToggleGrouping(column), column >= 0);
            Add("Clear grouping", () => SetGroupColumns([]));
        }
        else if (column >= 0)
        {
            menu.Items.Add(new Separator());
            Add("Group by this column", () => ToggleGrouping(column));
        }

        if (column >= 0)
        {
            Add("Sort ascending", () => SortBy(column, descending: false));
            Add("Sort descending", () => SortBy(column, descending: true));
            Add("Clear sort", () =>
            {
                state.SortColumn = -1;
                state.SortDescending = false;
                RebuildView();
            }, state.SortColumn >= 0);
            Add(frozenColumns.Contains(column) ? "Unpin column" : "Pin column", () => ToggleFrozen(column));
            Add("Hide this column", () => SetColumnVisible(column, false));
            Add("Filter column…", () => OpenColumnFilter(column, HeaderRectOf(position)));
            if (state.ColumnFilters.ContainsKey(column))
            {
                Add("Clear filter for this column", () => SetColumnFilter(column, null));
            }

            foreach ((ColumnAggregate aggregate, string symbol, string label) in AggregateChoices)
            {
                bool active = state.Aggregates.TryGetValue(column, out var wanted) && wanted.Contains(aggregate);
                int captured = column;
                Add($"{(active ? "✓ " : "  ")}{symbol} {label} summary",
                    () => SetAggregate(captured, aggregate, !active));
            }
        }

        if (hidden.Count > 0)
        {
            menu.Items.Add(new Separator());
            Add($"Show all columns ({hidden.Count} hidden)", () => SetAllColumnsVisible(true));
        }

        if (state.ColumnFilters.Count > 0)
        {
            menu.Items.Add(new Separator());
            Add("Clear all column filters", ClearFilters);
        }

        Menu = menu;
        menu.Closed += (_, _) => Menu = Menu == menu ? null : Menu;
        menu.Open(this);
    }

    /// <summary>The cells' menu while it is open.</summary>
    public ContextMenu? Menu { get; private set; }

    /// <summary>Whether a right-click opens the grid's own cell menu. Set false when the host
    /// assigns its own <see cref="Control.ContextMenu"/> and routes the items itself.</summary>
    public bool UseBuiltInMenu { get; set; } = true;

    /// <summary>Whether the pin/filter/group glyphs are drawn in every header. A compact host
    /// such as the history list turns them off and keeps the header labels readable.</summary>
    public bool ShowHeaderActions
    {
        get => showHeaderActions;
        set
        {
            if (showHeaderActions == value)
            {
                return;
            }

            showHeaderActions = value;
            InvalidateVisual();
        }
    }

    /// <summary>Whether each header ends with its column's type badge (TXT, INT, DT…). A compact
    /// host can drop it and give the label the width instead.</summary>
    public bool ShowTypeBadges
    {
        get => showTypeBadges;
        set
        {
            if (showTypeBadges == value)
            {
                return;
            }

            showTypeBadges = value;
            InvalidateVisual();
        }
    }

    private double ActionsWidth => showHeaderActions ? HeaderActionsWidth : 0;
    private double BadgeWidth => showTypeBadges ? BadgeReserve : 0;

    private Rect HeaderRectOf(int displayPosition) => new(
        DisplayX(displayPosition), HeaderTop, columnWidths[displayColumns[displayPosition]], HeaderHeight);

    /// <summary>The chosen cells as Excel copies them: a line per row, tabs between cells, a cell
    /// with a tab, a line break or a quote in quotes.</summary>
    public string ChosenText(bool includeHeaders = false)
    {
        if (table is null || viewRows.Count == 0 || displayColumns.Length == 0)
        {
            return string.Empty;
        }

        (int top, int left, int bottom, int right) = Chosen;
        var text = new StringBuilder();
        if (includeHeaders)
        {
            AppendRow(text, Enumerable.Range(left, right - left + 1).Select(p => table.Columns[displayColumns[p]].Header));
        }

        for (int row = top; row <= bottom; row++)
        {
            AppendRow(text, Enumerable.Range(left, right - left + 1).Select(p => TextAt(row, p)));
        }

        return text.ToString();

        static void AppendRow(StringBuilder into, IEnumerable<string> cells)
        {
            bool first = true;
            foreach (string cell in cells)
            {
                if (!first)
                {
                    into.Append('\t');
                }

                first = false;
                if (cell.AsSpan().IndexOfAny("\t\r\n\"") >= 0)
                {
                    into.Append('"').Append(cell.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
                }
                else
                {
                    into.Append(cell);
                }
            }

            into.Append(Environment.NewLine);
        }
    }

    /// <summary>The chosen cells as CSV, with the columns' headers first.</summary>
    public string CsvText(bool includeHeaders = true)
    {
        if (table is null || viewRows.Count == 0 || displayColumns.Length == 0)
        {
            return string.Empty;
        }

        (int top, int left, int bottom, int right) = Chosen;
        var text = new StringBuilder();
        if (includeHeaders)
        {
            AppendCsvRow(text, Enumerable.Range(left, right - left + 1).Select(p => table.Columns[displayColumns[p]].Header));
        }

        for (int row = top; row <= bottom; row++)
        {
            AppendCsvRow(text, Enumerable.Range(left, right - left + 1).Select(p => TextAt(row, p)));
        }

        return text.ToString();

        static void AppendCsvRow(StringBuilder into, IEnumerable<string> cells)
        {
            bool first = true;
            foreach (string cell in cells)
            {
                if (!first)
                {
                    into.Append(',');
                }

                first = false;
                if (cell.AsSpan().IndexOfAny(",\"\r\n") >= 0)
                {
                    into.Append('"').Append(cell.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
                }
                else
                {
                    into.Append(cell);
                }
            }

            into.Append(Environment.NewLine);
        }
    }

    /// <summary>The chosen rows as a JSON array of objects keyed by their column headers, values
    /// kept raw where they are numbers, booleans or dates.</summary>
    public string JsonText()
    {
        if (table is null || viewRows.Count == 0 || displayColumns.Length == 0)
        {
            return string.Empty;
        }

        (int top, int left, int bottom, int right) = Chosen;
        var text = new StringBuilder();
        text.Append('[');
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        string[] keys = Enumerable.Range(left, right - left + 1).Select(p =>
        {
            string header = table.Columns[displayColumns[p]].Header;
            int count = used.GetValueOrDefault(header) + 1;
            used[header] = count;
            return count == 1 ? header : $"{header}_{count}";
        }).ToArray();
        bool firstRow = true;
        for (int row = top; row <= bottom; row++)
        {
            if (!firstRow)
            {
                text.Append(',');
            }

            firstRow = false;
            text.Append(Environment.NewLine).Append("  {");
            bool firstCell = true;
            for (int position = left; position <= right; position++)
            {
                if (!firstCell)
                {
                    text.Append(',');
                }

                firstCell = false;
                text.Append(' ').Append(JsonString(keys[position - left])).Append(": ");
                ResultGridRow shown = viewRows[row];
                object? value = shown.IsGroup
                    ? TextAt(row, position)
                    : ValueAt(row, position);
                text.Append(JsonLiteral(value, table.Columns[displayColumns[position]]));
            }

            text.Append(" }");
        }

        text.Append(Environment.NewLine).Append(']');
        return text.ToString();
    }

    private static string JsonLiteral(object? value, ResultColumn column) => value switch
    {
        null or DBNull => "null",
        bool boolean => boolean ? "true" : "false",
        byte or sbyte or short or ushort or int or uint or long or ulong =>
            Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
        float number => number.ToString("R", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        decimal number => number.ToString("G29", CultureInfo.InvariantCulture),
        DateTime dateTime => JsonString(dateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
        DateOnly dateOnly => JsonString(dateOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        DateTimeOffset offset => JsonString(offset.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
        string text => JsonString(text),
        _ => JsonString(column.Format(value)),
    };

    private static string JsonString(string value)
    {
        var text = new StringBuilder(value.Length + 2);
        text.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default:
                    if (c < ' ')
                    {
                        text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        text.Append(c);
                    }

                    break;
            }
        }

        return text.Append('"').ToString();
    }

    /// <summary>Copies the chosen cells as tab-separated text, with headers where asked.</summary>
    public void CopySelection(bool includeHeaders = false) => Copy(ChosenText(includeHeaders));

    /// <summary>Copies the chosen cells as CSV, the production toolbar's copy.</summary>
    public void CopyCsv(bool includeHeaders = true) => Copy(CsvText(includeHeaders));

    /// <summary>Copies the chosen rows as JSON objects.</summary>
    public void CopyJson() => Copy(JsonText());

    private void Copy(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        LastCopiedText = text;
        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            _ = clipboard.SetTextAsync(text);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        vertical.Measure(availableSize);
        horizontal.Measure(availableSize);
        return new Size(
            double.IsInfinity(availableSize.Width) ? gutter + ContentWidth : availableSize.Width,
            double.IsInfinity(availableSize.Height)
                ? HeaderTop + HeaderHeight + ContentHeight + SummaryRowHeight
                : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double barWidth = vertical.DesiredSize.Width;
        double barHeight = horizontal.DesiredSize.Height;
        double summary = SummaryRowHeight;
        // Whether each bar is needed, given the room the other takes (and the summary row's).
        bool tall = HeaderTop + HeaderHeight + ContentHeight + summary > finalSize.Height;
        bool wide = gutter + ContentWidth > finalSize.Width - (tall ? barWidth : 0);
        tall |= HeaderTop + HeaderHeight + ContentHeight + summary > finalSize.Height - (wide ? barHeight : 0);
        vertical.IsVisible = tall;
        horizontal.IsVisible = wide;
        vertical.Arrange(new Rect(finalSize.Width - barWidth, HeaderTop + HeaderHeight, barWidth,
            Math.Max(0, finalSize.Height - (HeaderTop + HeaderHeight) - summary - (wide ? barHeight : 0))));
        horizontal.Arrange(new Rect(gutter, finalSize.Height - summary - barHeight, Math.Max(0, finalSize.Width - gutter - (tall ? barWidth : 0)), barHeight));
        scroll = ClampScroll(scroll);
        UpdateScrollBars();
        return finalSize;
    }

    private void OnScrollBarChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (updatingBars || e.Property != RangeBase.ValueProperty)
        {
            return;
        }

        ScrollTo(sender == vertical ? new Vector(scroll.X, vertical.Value) : new Vector(horizontal.Value, scroll.Y));
    }

    private void UpdateScrollBars()
    {
        updatingBars = true;
        Rect body = Body;
        vertical.Maximum = Math.Max(0, ContentHeight - body.Height);
        vertical.ViewportSize = body.Height;
        vertical.LargeChange = body.Height;
        vertical.SmallChange = RowHeight;
        vertical.Value = scroll.Y;
        horizontal.Maximum = Math.Max(0, ContentWidth - body.Width);
        horizontal.ViewportSize = body.Width;
        horizontal.LargeChange = body.Width;
        horizontal.SmallChange = charWidth * 8;
        horizontal.Value = scroll.X;
        updatingBars = false;
    }

    private void Restyle()
    {
        palette = null;
        texts.Clear();
        FollowFont();
        InvalidateVisual();
    }

    /// <summary>The inherited text font taken for the cells, the columns refitted when it changed
    /// beyond the planned widths only where the measure moved.</summary>
    private void FollowFont()
    {
        FontFamily family = TextElement.GetFontFamily(this) ?? FontFamily.Default;
        Typeface next = new(family);
        if (next.FontFamily.Equals(plain.FontFamily))
        {
            if (charWidth == 0)
            {
                MeasureCharWidth(next);
            }

            return;
        }

        plain = next;
        medium = new Typeface(family, FontStyle.Normal, FontWeight.Medium);
        bold = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
        badgeTypeface = new Typeface(family, FontStyle.Normal, FontWeight.Bold);
        nullTypeface = new Typeface(family, FontStyle.Italic, FontWeight.SemiBold);
        MeasureCharWidth(next);
        texts.Clear();
        RebuildDisplay();
        InvalidateArrange();
        InvalidateVisual();
    }

    private void MeasureCharWidth(Typeface typeface)
    {
        var measure = new FormattedText("0", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, FontSize, Brushes.Black);
        charWidth = Math.Max(1, measure.WidthIncludingTrailingWhitespace);
    }

    public override void Render(DrawingContext context)
    {
        Palette colours = palette ??= Palette.From(this);
        Rect bounds = new(Bounds.Size);
        context.FillRectangle(colours.Background, bounds);
        if (table is null || displayColumns.Length == 0)
        {
            return;
        }

        Rect body = Body;
        int rows = viewRows.Count;
        int firstRow = Math.Min(rows, (int)(scroll.Y / RowHeight));
        int lastRow = Math.Min(rows - 1, (int)((scroll.Y + body.Height) / RowHeight));
        (int top, int left, int bottom, int right) = Chosen;
        bool hasCells = rows > 0;
        bool hasChosen = hasCells && showSelection;
        IBrush chosen = IsFocused ? colours.Selection : colours.SelectionInactive;

        // The display positions on screen: the frozen ones always, the scrolling ones by the offset.
        var visible = new List<int>(FrozenColumnCount + 16);
        for (int position = 0; position < FrozenColumnCount; position++)
        {
            visible.Add(position);
        }

        int firstScrolled = FrozenColumnCount;
        int lastScrolled = displayColumns.Length - 1;
        if (displayColumns.Length > FrozenColumnCount)
        {
            double frozen = FrozenWidth;
            firstScrolled = Math.Max(FrozenColumnCount, ColumnAtContent(frozen + scroll.X));
            lastScrolled = Math.Min(displayColumns.Length - 1,
                ColumnAtContent(frozen + scroll.X + Math.Max(0, body.Width - frozen)));
            for (int position = firstScrolled; position <= lastScrolled; position++)
            {
                visible.Add(position);
            }
        }

        // The frozen split is two panes: the frozen columns stand in theirs, and the scrolling
        // columns are clipped to the pane behind the separator, so a column scrolled partway
        // under the frozen one is covered by it instead of drawn over it.
        int frozenShown = Math.Min(FrozenColumnCount, visible.Count);
        int[] frozenVisible = visible.Take(frozenShown).ToArray();
        int[] scrolledVisible = visible.Skip(frozenShown).ToArray();
        Rect frozenArea = new(body.X, body.Y, FrozenWidth, body.Height);
        Rect scrolledArea = new(body.X + FrozenWidth, body.Y, Math.Max(0, body.Width - FrozenWidth), body.Height);

        double X(int position) => DisplayX(position);
        double Y(int row) => body.Y + row * RowHeight - scroll.Y;

        using (context.PushClip(body))
        {
            // Row grounds: group bands by level, then the alternating striping of the leaves.
            for (int row = firstRow; row <= lastRow; row++)
            {
                ResultGridRow shown = viewRows[row];
                IBrush? ground = shown.IsGroup
                    ? colours.GroupGround(Math.Min(shown.Level, 2))
                    : row % 2 == 1 ? colours.RowAlt : null;
                if (ground is not null)
                {
                    context.FillRectangle(ground, new Rect(body.X, Y(row), body.Width, RowHeight));
                }


            }

            // The chosen range's ground, per pane and per column: a scrolled column's share
            // disappears under the frozen pane at the separator, like its cells do, instead of
            // bleeding into it; the frozen columns' share stays in theirs.
            void DrawSelectionIn(Rect area, int firstPosition, int lastPositionExclusive)
            {
                int from = Math.Max(left, firstPosition);
                int to = Math.Min(right, lastPositionExclusive - 1);
                if (!hasChosen || bottom < firstRow || top > lastRow || to < from)
                {
                    return;
                }

                double y0 = Math.Max(body.Y, Y(top));
                double y1 = Math.Min(body.Bottom, Y(bottom + 1));
                double x0 = Math.Max(area.X, X(from));
                double x1 = Math.Min(area.Right, X(to + 1));
                if (x1 > x0 && y1 > y0)
                {
                    context.FillRectangle(chosen, new Rect(x0, y0, x1 - x0, y1 - y0));
                }
            }

            if (frozenVisible.Length > 0)
            {
                using (context.PushClip(frozenArea))
                {
                    DrawSelectionIn(frozenArea, 0, FrozenColumnCount);
                }
            }

            if (scrolledVisible.Length > 0)
            {
                using (context.PushClip(scrolledArea))
                {
                    DrawSelectionIn(scrolledArea, FrozenColumnCount, displayColumns.Length);
                }
            }

            void DrawCells(IReadOnlyList<int> positions)
            {
                for (int row = firstRow; row <= lastRow; row++)
                {
                    foreach (int position in positions)
                    {
                        DrawCell(context, row, position, new Rect(X(position), Y(row), columnWidths[displayColumns[position]], RowHeight), colours);
                    }
                }
            }

            void DrawVerticalLines(IReadOnlyList<int> positions)
            {
                double gridBottom = Math.Min(body.Bottom, Y(rows));
                foreach (int position in positions)
                {
                    int column = displayColumns[position];
                    context.FillRectangle(colours.Line, new Rect(X(position) + columnWidths[column] - 1, body.Y, 1, gridBottom - body.Y));
                }
            }

            void DrawCaretIfIn(bool frozen)
            {
                if (!hasChosen || caret.Row < firstRow || caret.Row > lastRow || (caret.Column < FrozenColumnCount) != frozen)
                {
                    return;
                }

                int caretColumn = displayColumns[caret.Column];
                context.DrawRectangle(colours.CaretPen, new Rect(X(caret.Column) + 0.5, Y(caret.Row) + 0.5, columnWidths[caretColumn] - 2, RowHeight - 2));
            }

            if (frozenVisible.Length > 0)
            {
                using (context.PushClip(frozenArea))
                {
                    DrawCells(frozenVisible);
                    DrawVerticalLines(frozenVisible);
                    DrawCaretIfIn(frozen: true);
                }
            }

            if (scrolledVisible.Length > 0)
            {
                using (context.PushClip(scrolledArea))
                {
                    DrawCells(scrolledVisible);
                    DrawVerticalLines(scrolledVisible);
                    DrawCaretIfIn(frozen: false);
                }
            }

            // The grid's horizontal lines, a pixel each, after the cells so a long text never covers one.
            double gridRight = Math.Min(body.Right, body.X + ContentWidth - scroll.X);
            for (int row = firstRow; row <= lastRow; row++)
            {
                context.FillRectangle(colours.Line, new Rect(body.X, Y(row + 1) - 1, gridRight - body.X, 1));
            }

            if (FrozenColumnCount > 0)
            {
                context.FillRectangle(colours.Line, new Rect(body.X + FrozenWidth, body.Y, 1, body.Height));
            }
        }

        // The grouping area: while grouped it lists the levels as chips (drag to reorder, × to
        // remove); while a header is dragged it is the drop target that groups by that column.
        if (ShowGroupingStrip)
        {
            Rect strip = new(0, 0, bounds.Width, GroupingStripHeight);
            bool dropTarget = headerDragging && headerDragPoint.Y < GroupingStripHeight && headerDragPoint.Y < headerPressY - 4;
            context.FillRectangle(dropTarget ? colours.ActiveTab : colours.GroupingPanel, strip);
            using (context.PushClip(strip))
            {
                double x = Pad;
                var label = new FormattedText("GROUP BY", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold, 10, colours.GroupChipForeground);
                context.DrawText(label, new Point(x, Math.Round((GroupingStripHeight - label.Height) / 2)));
                x += label.WidthIncludingTrailingWhitespace + 8;

                foreach ((Rect rect, int level) in ComputeChips())
                {
                    Rect chip = rect;
                    if (level == chipPressLevel && chipDragging)
                    {
                        chip = new Rect(rect.X + chipDragX - chipPressX, rect.Y, rect.Width, rect.Height);
                    }

                    var grip = new FormattedText("⠿", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, 12, colours.GroupChipForeground);
                    var face = new FormattedText(table.Columns[state.GroupColumns[level]].Header,
                        CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, 11, colours.GroupChipForeground);
                    var cross = new FormattedText("×", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, 12, colours.GroupChipForeground);
                    StreamGeometry chipGeometry = RoundedRect(chip, 4);
                    context.DrawGeometry(colours.GroupChipBackground, new Pen(colours.GroupChipForeground, 1), chipGeometry);
                    context.DrawText(grip, new Point(chip.X + 5, chip.Y + Math.Round((chip.Height - grip.Height) / 2)));
                    context.DrawText(face, new Point(chip.X + 5 + grip.WidthIncludingTrailingWhitespace + 5,
                        chip.Y + Math.Round((chip.Height - face.Height) / 2)));
                    context.DrawText(cross, new Point(chip.Right - 5 - cross.WidthIncludingTrailingWhitespace,
                        chip.Y + Math.Round((chip.Height - cross.Height) / 2)));
                    x = rect.Right + 4;
                }

                string hintText = state.GroupColumns.Count > 0
                    ? "Drag another column here to add a grouping level"
                    : "Drag a column header here to group rows";
                var hint = new FormattedText(hintText, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, 11, colours.GroupingHint);
                context.DrawText(hint, new Point(x + 4, Math.Round((GroupingStripHeight - hint.Height) / 2)));

                if (state.GroupColumns.Count > 0)
                {
                    var clear = new FormattedText("Clear", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, 11, colours.GroupChipForeground);
                    context.DrawText(clear, new Point(bounds.Width - 12 - clear.WidthIncludingTrailingWhitespace,
                        Math.Round((GroupingStripHeight - clear.Height) / 2)));
                }
            }

            context.FillRectangle(colours.Line, new Rect(0, GroupingStripHeight - 1, bounds.Width, 1));
        }
        // The header: grip, uppercase alias, sort arrow, type badge, then filter/pin/group actions.
        Rect header = new(body.X, HeaderTop, body.Width, HeaderHeight);
        context.FillRectangle(colours.Header, new Rect(0, HeaderTop, bounds.Width, HeaderHeight));
        using (context.PushClip(header))
        {
            void DrawHeaderCells(IReadOnlyList<int> positions)
            {
                foreach (int position in positions)
                {
                    int column = displayColumns[position];
                    Rect place = new(X(position), HeaderTop, columnWidths[column], HeaderHeight);
                    ResultColumn definition = table.Columns[column];
                    bool sorted = state.SortColumn == column;

                    using (context.PushOpacity(0.45))
                    {
                        var grip = new FormattedText("⠿", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, plain, HeaderLabelSize, colours.Muted);
                        context.DrawText(grip, new Point(place.X + 2, place.Y + Math.Round((HeaderHeight - grip.Height) / 2)));
                    }

                    double labelRoom = place.Width - GripWidth - BadgeWidth - ActionsWidth
                        - (sorted ? SortArrowRoom : 0);
                    var name = new FormattedText(definition.Header.ToUpperInvariant(), CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight, sorted ? bold : medium, HeaderLabelSize, colours.Text)
                    {
                        MaxTextWidth = Math.Max(1, labelRoom - (2 * Pad)),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    DrawText(context, name, new Rect(place.X + GripWidth, place.Y, labelRoom, HeaderHeight), number: false);
                    if (sorted)
                    {
                        // The label is drawn with the cell padding inside the header, so the arrow
                        // starts after that padding as well as the text; otherwise it sits on the Y.
                        double arrowX = Math.Min(place.X + GripWidth + Pad + name.WidthIncludingTrailingWhitespace + 5,
                            place.Right - ActionsWidth - BadgeWidth - ArrowSize - 2);
                        DrawGlyph(context, state.SortDescending ? ArrowDownGlyph : ArrowUpGlyph,
                            colours.Accent, new Point(arrowX, HeaderTop + (HeaderHeight - ArrowSize) / 2), ArrowSize);
                    }

                    if (showTypeBadges)
                    {
                        string badge = definition.Badge;
                        var badgeText = new FormattedText(badge, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, badgeTypeface, 8, colours.Badge(definition));
                        double badgeX = place.Right - ActionsWidth - BadgeReserve;
                        double pillWidth = badgeText.WidthIncludingTrailingWhitespace + 6;
                        Rect pill = new(badgeX + Math.Max(0, (BadgeReserve - pillWidth) / 2), HeaderTop + (HeaderHeight - 13) / 2, pillWidth, 13);
                        context.DrawGeometry(colours.BadgeBackground(definition), null, RoundedRect(pill, 2));
                        context.DrawText(badgeText, new Point(pill.X + 3, pill.Y + Math.Round((pill.Height - badgeText.Height) / 2)));
                    }

                    if (showHeaderActions)
                    {
                        DrawAction(context, PinGlyph, place.Right - 3 * ActionWidth,
                            frozenColumns.Contains(column), colours, HeaderTop);
                        DrawAction(context, FilterGlyph, place.Right - 2 * ActionWidth,
                            state.ColumnFilters.TryGetValue(column, out var filter) && filter.Count > 0, colours, HeaderTop);
                        DrawAction(context, GroupGlyph, place.Right - ActionWidth,
                            state.GroupColumns.Contains(column), colours, HeaderTop);
                    }

                    context.FillRectangle(colours.Line, new Rect(place.Right - 1, place.Y, 1, HeaderHeight));
                }
            }

            if (frozenVisible.Length > 0)
            {
                using (context.PushClip(new Rect(header.X, HeaderTop, FrozenWidth, HeaderHeight)))
                {
                    DrawHeaderCells(frozenVisible);
                }
            }

            if (scrolledVisible.Length > 0)
            {
                using (context.PushClip(new Rect(header.X + FrozenWidth, HeaderTop, Math.Max(0, header.Width - FrozenWidth), HeaderHeight)))
                {
                    DrawHeaderCells(scrolledVisible);
                }
            }

            if (headerDragging && headerPressPosition >= 0)
            {
                int target = DisplayColumnAt(headerDragX);
                if (target >= 0)
                {
                    double lineX = headerDragX > DisplayX(target) + columnWidths[displayColumns[target]] / 2
                        ? DisplayX(target) + columnWidths[displayColumns[target]]
                        : DisplayX(target);
                    Rect lineClip = target < FrozenColumnCount
                        ? new Rect(header.X, HeaderTop, FrozenWidth, HeaderHeight)
                        : new Rect(header.X + FrozenWidth, HeaderTop, Math.Max(0, header.Width - FrozenWidth), HeaderHeight);
                    using (context.PushClip(lineClip))
                    {
                        context.FillRectangle(colours.Accent, new Rect(lineX, HeaderTop, 2, HeaderHeight));
                    }
                }
            }
        }

        // The row-number gutter: an opt-in Passenger extra, off by default as production has none.
        if (showRowNumbers)
        {
            Rect side = new(0, body.Y, gutter, body.Height);
            context.FillRectangle(colours.Header, new Rect(0, HeaderTop + HeaderHeight, gutter, bounds.Height - (HeaderTop + HeaderHeight)));
            using (context.PushClip(side))
            {
                for (int row = firstRow; row <= lastRow; row++)
                {
                    ResultGridRow shown = viewRows[row];
                    if (shown.IsGroup)
                    {
                        context.FillRectangle(colours.GroupGutter, new Rect(0, Y(row), gutter, RowHeight));
                        continue;
                    }

                    Rect place = new(0, Y(row), gutter, RowHeight);
                    if (hasChosen && row >= top && row <= bottom)
                    {
                        context.FillRectangle(colours.ActiveTab, place);
                    }

                    DrawText(context, Text(row + 1, GutterPosition, gutter, plain, colours.Muted)!, place, number: true);
                }
            }
        }

        if (HasSummary)
        {
            DrawSummary(context, colours, visible, bounds);
        }

        context.FillRectangle(colours.Line, new Rect(0, HeaderTop + HeaderHeight - 1, bounds.Width, 1));
        context.FillRectangle(colours.Line, new Rect(gutter - 1, 0, 1, bounds.Height));
        if (FrozenColumnCount > 0)
        {
            context.FillRectangle(colours.Line, new Rect(gutter + FrozenWidth, 0, 1, bounds.Height));
        }

        DrawHeaderGhost(context, colours);
    }

    /// <summary>The production header-drag ghost: the dragged column's name in a bordered chip
    /// beside the pointer, over the grouping strip and header. It stays inside the control so
    /// it stays readable at the edges; production's popup may overhang the window.</summary>
    private void DrawHeaderGhost(DrawingContext context, Palette colours)
    {
        if (DragGhost is not { } ghost)
        {
            return;
        }

        var label = new FormattedText(ghost.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            plain, HeaderLabelSize, colours.Text);
        using (context.PushOpacity(0.94))
        {
            context.DrawGeometry(colours.Header, new Pen(colours.Accent, 1), RoundedRect(ghost.Rect, 4));
            context.DrawText(label, new Point(ghost.Rect.X + 8,
                ghost.Rect.Y + Math.Round((ghost.Rect.Height - label.Height) / 2)));
        }
    }

    /// <summary>The drag ghost's chip and words while a header is dragged; null otherwise.</summary>
    private (Rect Rect, string Text)? DragGhost
    {
        get
        {
            if (!headerDragging || headerPressPosition < 0 || headerPressPosition >= displayColumns.Length ||
                table is null)
            {
                return null;
            }

            string text = table.Columns[displayColumns[headerPressPosition]].Header.ToUpperInvariant();
            var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                plain, HeaderLabelSize, Brushes.Black);
            double width = label.WidthIncludingTrailingWhitespace + 18;
            double height = label.Height + 8;
            double x = Math.Max(2, Math.Min(headerDragPoint.X + 6, Bounds.Width - width - 2));
            double y = Math.Max(2, Math.Min(headerDragPoint.Y + 6, Bounds.Height - height - 2));
            return (new Rect(x, y, width, height), text);
        }
    }

    public bool IsDragGhostVisible => DragGhost is not null;

    public string DragGhostText => DragGhost?.Text ?? string.Empty;

    public Rect DragGhostRect => DragGhost?.Rect ?? default;

    /// <summary>The gutter's column inside the laid-out text cache, past any shown column.</summary>
    private const int GutterPosition = 0xFFFF;

    private static void DrawAction(DrawingContext context, Geometry glyph, double zoneLeft, bool active, Palette colours, double top)
    {
        using (context.PushOpacity(active ? 1 : 0.62))
        {
            DrawGlyph(context, glyph, active ? colours.Accent : colours.Muted,
                new Point(zoneLeft + (ActionWidth / 2) - 6, top + (HeaderHeight - 12) / 2), 12);
        }
    }

    /// <summary>A rounded rectangle as a geometry, for chips and type badges.</summary>
    private static StreamGeometry RoundedRect(Rect rect, double radius)
    {
        var geometry = new StreamGeometry();
        using StreamGeometryContext ctx = geometry.Open();
        double x = rect.X;
        double y = rect.Y;
        double right = rect.Right;
        double bottom = rect.Bottom;
        double r = Math.Min(radius, Math.Min(rect.Width / 2, rect.Height / 2));
        ctx.BeginFigure(new Point(x + r, y), isFilled: false);
        ctx.LineTo(new Point(right - r, y));
        ctx.ArcTo(new Point(right, y + r), new Size(r, r), 0, isLargeArc: false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(right, bottom - r));
        ctx.ArcTo(new Point(right - r, bottom), new Size(r, r), 0, isLargeArc: false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(x + r, bottom));
        ctx.ArcTo(new Point(x, bottom - r), new Size(r, r), 0, isLargeArc: false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(x, y + r));
        ctx.ArcTo(new Point(x + r, y), new Size(r, r), 0, isLargeArc: false, SweepDirection.Clockwise);
        ctx.EndFigure(true);
        return geometry;
    }

    private static void DrawGlyph(DrawingContext context, Geometry glyph, IBrush brush, Point at, double size)
    {
        using (context.PushTransform(Matrix.CreateScale(size / 12, size / 12) * Matrix.CreateTranslation(at.X, at.Y)))
        {
            context.DrawGeometry(brush, null, glyph);
        }
    }

    private void DrawSummary(DrawingContext context, Palette colours, List<int> visible, Rect bounds)
    {
        double height = SummaryRowHeight;
        Rect strip = new(gutter, Bounds.Height - height, Body.Width, height);
        context.FillRectangle(colours.Header, new Rect(0, strip.Y, bounds.Width, height));
        context.FillRectangle(colours.Line, new Rect(0, strip.Y, bounds.Width, 1));
        void DrawSummaryCells(IReadOnlyList<int> positions)
        {
            foreach (int position in positions)
            {
                int column = displayColumns[position];
                double width = columnWidths[column];
                Rect place = new(DisplayX(position), strip.Y, width, height);
                context.FillRectangle(colours.Line, new Rect(place.Right - 1, strip.Y, 1, height));
                string[] lines = summaryLines[column];
                if (lines.Length == 0)
                {
                    continue;
                }

                double top = strip.Y + Math.Round((height - (lines.Length * SummaryLineHeight)) / 2);
                for (int line = 0; line < lines.Length; line++)
                {
                    // One cache token per line: SummaryToken, -1, -2, … all stand above any row's.
                    if (Text(SummaryToken - line, position, width, bold, colours.Text,
                            emphasized: true, size: SummaryTextSize) is { } text)
                    {
                        DrawText(context, text,
                            new Rect(place.X, top + (line * SummaryLineHeight), width, SummaryLineHeight),
                            number: true);
                    }
                }
            }
        }

        int frozenShown = Math.Min(FrozenColumnCount, visible.Count);
        if (frozenShown > 0)
        {
            using (context.PushClip(new Rect(strip.X, strip.Y, FrozenWidth, height)))
            {
                DrawSummaryCells(visible.Take(frozenShown).ToArray());
            }
        }

        if (visible.Count > frozenShown)
        {
            using (context.PushClip(new Rect(strip.X + FrozenWidth, strip.Y, Math.Max(0, strip.Width - FrozenWidth), height)))
            {
                DrawSummaryCells(visible.Skip(frozenShown).ToArray());
            }
        }
    }

    private void DrawCell(DrawingContext context, int row, int position, Rect place, Palette colours)
    {
        ResultGridRow shown = viewRows[row];
        int column = displayColumns[position];
        ResultColumn definition = table!.Columns[column];

        if (matched.Count > 0 && matched.Contains(Spot((row, position))))
        {
            context.FillRectangle(Spot((row, position)) == currentMatch ? colours.SearchCurrent : colours.SearchMatch, place);
        }

        if (shown.IsGroup)
        {
            DrawGroupCell(context, row, position, column, place, colours);
            return;
        }

        object? value = ValueAt(row, position);
        if (ResultColumn.IsNull(value))
        {
            DrawNullBadge(context, place, colours);
            return;
        }

        ResultCellKind kind = definition.KindOf(value);
        (int top, int left, int bottom, int right) = Chosen;
        bool selected = showSelection && row >= top && row <= bottom && position >= left && position <= right;
        IBrush brush = CellTextBrush(kind, value, selected, colours);
        if (Text(row + 1, position, place.Width, plain, brush, selected: selected) is { } text)
        {
            DrawText(context, text, place, number: kind == ResultCellKind.Numeric);
        }
    }

    /// <summary>A value's own colour outside the selection; inside it the neutral text brush,
    /// since the production light-blue ground would leave blue values hard to read.</summary>
    private static IBrush CellTextBrush(ResultCellKind kind, object? value, bool selected, Palette colours) =>
        selected
            ? colours.Text
            : kind switch
            {
                ResultCellKind.Numeric => colours.Numeric,
                ResultCellKind.Temporal => colours.Temporal,
                ResultCellKind.Boolean => value is true ? colours.BoolTrue : colours.BoolFalse,
                _ => colours.TextCell,
            };

    /// <summary>The brush a leaf cell's text is drawn with, for the contrast rule's test.</summary>
    internal IBrush CellTextBrushAt(int row, int position)
    {
        Palette colours = palette ??= Palette.From(this);
        ResultGridRow shown = viewRows[row];
        int column = displayColumns[position];
        object? value = ValueAt(row, position);
        (int top, int left, int bottom, int right) = Chosen;
        bool selected = showSelection && row >= top && row <= bottom && position >= left && position <= right;
        return CellTextBrush(table!.Columns[column].KindOf(value), value, selected, colours);
    }

    private void DrawGroupCell(DrawingContext context, int row, int position, int column, Rect place, Palette colours)
    {
        ResultGridRow shown = viewRows[row];
        if (position == 0)
        {
            // Every level's label stands in the first column, stepped right by level, as the
            // production label column draws it; the grouping columns themselves hold aggregates.
            double indent = shown.Level * GroupIndent;
            double expanderX = place.X + indent + 4;
            var glyph = new FormattedText(shown.IsExpanded ? "▾" : "▸", CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, plain, 10, colours.GroupText);
            context.DrawText(glyph, new Point(expanderX + Math.Round((ExpanderWidth - glyph.WidthIncludingTrailingWhitespace) / 2),
                place.Y + Math.Round((RowHeight - glyph.Height) / 2)));
            double labelX = expanderX + ExpanderWidth + 4;
            if (Text(row + 1, position, place.Width - (labelX - place.X), bold, colours.GroupText, emphasized: true) is { } label)
            {
                DrawText(context, label, new Rect(labelX, place.Y, place.Width - (labelX - place.X), RowHeight), number: false);
            }

            return;
        }

        if (Text(row + 1, position, place.Width, plain, colours.GroupAggregate) is { } text)
        {
            DrawText(context, text, place, number: table!.Columns[column].IsNumeric);
        }
    }

    /// <summary>A null as its bordered badge, so it cannot be mistaken for literal text.</summary>
    private void DrawNullBadge(DrawingContext context, Rect place, Palette colours)
    {
        var text = new FormattedText("NULL", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, nullTypeface, 9, colours.NullText);
        double width = text.WidthIncludingTrailingWhitespace + 8;
        var badge = new Rect(place.X + Pad, place.Y + (RowHeight - 15) / 2, Math.Min(width, place.Width - Pad), 15);
        using (context.PushClip(place))
        {
            context.FillRectangle(colours.NullBackground, badge);
            context.DrawRectangle(new Pen(colours.NullBorder, 1), badge);
            context.DrawText(text, new Point(badge.X + 4, badge.Y + Math.Round((badge.Height - text.Height) / 2)));
        }
    }

    private static void DrawText(DrawingContext context, FormattedText text, Rect place, bool number)
    {
        double x = number ? place.Right - Pad - text.WidthIncludingTrailingWhitespace : place.X + Pad;
        context.DrawText(text, new Point(Math.Max(place.X + Pad, x), place.Y + Math.Round((place.Height - text.Height) / 2)));
    }

    /// <summary>A cell's text laid out to its width, cut short with an ellipsis; kept while it is
    /// drawn, so a frame lays out only the cells newly scrolled in. Row tokens are the display row
    /// plus one, <see cref="SummaryToken"/> and below the summary row's lines (one token each),
    /// and <see cref="GutterPosition"/> a row's number.</summary>
    private FormattedText? Text(int token, int position, double width, Typeface typeface, IBrush brush, bool emphasized = false, double size = FontSize, bool selected = false)
    {
        long key = ((long)token << 25) | ((emphasized ? 1L : 0L) << 24) | ((selected ? 1L : 0L) << 23) |
            ((long)size << 16) | (uint)position;
        if (texts.TryGetValue(key, out FormattedText? kept))
        {
            return kept;
        }

        if (texts.Count >= KeptTexts)
        {
            texts.Clear();
        }

        string shown = ShownText(token, position);
        if (shown.Length == 0)
        {
            texts[key] = null;
            return null;
        }

        var text = new FormattedText(shown, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush)
        {
            MaxTextWidth = Math.Max(1, width - 2 * Pad),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        texts[key] = text;
        return text;
    }

    private string ShownText(int token, int position)
    {
        if (token <= SummaryToken && token > SummaryToken - AggregateChoices.Length)
        {
            int summaryColumn = displayColumns[position];
            string[] lines = summaryLines[summaryColumn];
            int line = SummaryToken - token;
            return line < lines.Length ? lines[line] : string.Empty;
        }

        ResultGridRow shown = viewRows[token - 1];
        if (position == GutterPosition)
        {
            return (shown.SourceIndex + 1).ToString(CultureInfo.InvariantCulture);
        }

        int column = displayColumns[position];
        if (shown.IsGroup)
        {
            return position == 0
                ? shown.Label
                : shown.AggregateTexts?[column] ?? string.Empty;
        }

        return table!.Columns[column].Format(ValueAt(token - 1, position));
    }

    /// <summary>Opens the column's filter flyout (distinct values with counts, and its aggregates
    /// tab) anchored under the header cell at <paramref name="headerRect"/>, and returns its flyout
    /// (null where the column does not stand). A flyout on an invisible anchor button, not a bare
    /// popup: a popup measures an auto-height panel loosely enough that the values list inside
    /// realizes no items at all.</summary>
    public Flyout? OpenColumnFilter(int tableColumn, Rect? headerRect = null)
    {
        if (table is null || tableColumn < 0 || tableColumn >= table.ColumnCount)
        {
            return null;
        }

        int position = DisplayPositionOf(tableColumn);
        Rect rect = headerRect ?? HeaderRectOf(position);
        Palette colours = palette ??= Palette.From(this);

        List<int> source = ResultViewBuilder.FilterIndexes(table, state, excludeFilterColumn: tableColumn);
        Dictionary<string, int> counts = ResultViewBuilder.CountDistinct(table, tableColumn, source);
        var options = counts
            .Select(pair => new FilterOption(pair.Key, pair.Value))
            .OrderBy(static option => option.Text, StringComparer.OrdinalIgnoreCase)
            .ToList();
        state.ColumnFilters.TryGetValue(tableColumn, out var selectedValues);
        foreach (FilterOption option in options)
        {
            option.IsSelected = selectedValues is null || selectedValues.Contains(option.Text);
        }

        int totalValues = options.Count;
        bool truncated = totalValues > FilterValueLimit;

        var panel = new Border
        {
            Background = colours.Background,
            BorderBrush = colours.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            BoxShadow = BoxShadows.Parse("0 12 36 0 #66000000"),
            Width = 368,
            MaxHeight = 560,
            ClipToBounds = true,
        };
        var root = new DockPanel { LastChildFill = true };
        panel.Child = root;

        string header = table.Columns[tableColumn].Header;
        var close = new Button
        {
            Content = "×",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = colours.Muted,
            Width = 22,
            Height = 22,
            MinWidth = 22,
            Padding = new Thickness(0),
            FontSize = 15,
            Focusable = false,
        };
        ToolTip.SetTip(close, "Close");
        var heading = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock { Text = "FILTER COLUMN", FontSize = 9, FontWeight = FontWeight.Bold, Foreground = colours.Muted },
                new TextBlock { Text = header, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = colours.Text },
            },
        };
        var headerGrid = new AvaloniaGrid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(12, 8, 10, 8),
        };
        headerGrid.Children.Add(heading);
        AvaloniaGrid.SetColumn(close, 1);
        headerGrid.Children.Add(close);
        var headerBorder = new Border
        {
            Background = colours.Header,
            BorderBrush = colours.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid,
        };
        DockPanel.SetDock(headerBorder, Dock.Top);
        root.Children.Add(headerBorder);

        var filterTab = new Button
        {
            Content = "Filter",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 2),
            BorderBrush = Brushes.Transparent,
            Foreground = colours.Muted,
            Padding = new Thickness(8, 0),
            Height = 22,
            FontSize = 10,
            Focusable = false,
        };
        var summaryTab = new Button
        {
            Content = "Summary",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 2),
            BorderBrush = Brushes.Transparent,
            Foreground = colours.Muted,
            Padding = new Thickness(8, 0),
            Height = 22,
            FontSize = 10,
            Focusable = false,
        };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { filterTab, summaryTab } };
        var tabsHost = new Border
        {
            BorderBrush = colours.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 0),
            Child = tabs,
        };
        DockPanel.SetDock(tabsHost, Dock.Top);
        root.Children.Add(tabsHost);

        var paneHost = new AvaloniaGrid();
        root.Children.Add(paneHost);

        var filterPane = new DockPanel { LastChildFill = true };
        var filterBody = new DockPanel
        {
            LastChildFill = true,
            Margin = new Thickness(12, 10, 12, 8),
        };
        var byStack = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "FILTER BY", FontSize = 9, FontWeight = FontWeight.Bold, Foreground = colours.Muted },
                new ComboBox
                {
                    ItemsSource = FilterModes,
                    SelectedIndex = 0,
                    FontSize = 10,
                    Height = 26,
                    Padding = new Thickness(6, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                },
            },
        };
        DockPanel.SetDock(byStack, Dock.Top);
        filterBody.Children.Add(byStack);

        var search = new TextBox
        {
            PlaceholderText = "Search values…",
            FontSize = 10,
            Height = 26,
            Padding = new Thickness(6, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 9, 0, 0),
        };
        DockPanel.SetDock(search, Dock.Top);
        filterBody.Children.Add(search);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 7, 0, 0) };
        var all = PanelButton("Select all", colours);
        var none = PanelButton("Deselect all", colours);
        var invert = PanelButton("Invert", colours);
        actions.Children.Add(all);
        actions.Children.Add(none);
        actions.Children.Add(invert);
        DockPanel.SetDock(actions, Dock.Top);
        filterBody.Children.Add(actions);

        var selection = new TextBlock { FontSize = 10, Foreground = colours.Muted, Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(selection, Dock.Bottom);
        filterBody.Children.Add(selection);

        var list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontSize = 10,
            MinHeight = 90,
            MaxHeight = 230,
            Foreground = colours.Text,
        };
        // Production keeps the value rows at 22 px: the item contributes no height of its own
        // and the checkbox inside is 22 px tall with 10 px text.
        list.Styles.Add(new global::Avalonia.Styling.Style(s => s.OfType<ListBoxItem>())
        {
            Setters =
            {
                new global::Avalonia.Styling.Setter(Control.MinHeightProperty, 0.0),
                new global::Avalonia.Styling.Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new global::Avalonia.Styling.Setter(Layoutable.MarginProperty, new Thickness(0)),
                new global::Avalonia.Styling.Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
            },
        });
        FuncControlTemplate<CheckBox> checkTemplate = FilterCheckTemplate(colours);
        list.ItemTemplate = new FuncDataTemplate<FilterOption>((option, _) =>
        {
            if (option is null)
            {
                return new Border();
            }

            var value = new TextBlock
            {
                Text = option.Text,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var count = new TextBlock
            {
                Text = option.Count.ToString("N0", CultureInfo.CurrentCulture),
                FontSize = 9,
                Foreground = colours.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            var content = new AvaloniaGrid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { value, count },
            };
            AvaloniaGrid.SetColumn(count, 1);
            var checkBox = new CheckBox
            {
                Content = content,
                FontSize = 10,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                MinHeight = 22,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsChecked = option.IsSelected,
                Tag = option.Text,
                Foreground = colours.Text,
                Template = checkTemplate,
            };
            checkBox.Click += (_, _) =>
            {
                option.IsSelected = checkBox.IsChecked == true;
                UpdateSelection();
            };
            return checkBox;
        });
        var listHost = new Border
        {
            Background = colours.Background,
            BorderBrush = colours.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(3),
            Margin = new Thickness(0, 8, 0, 0),
            Child = list,
        };
        filterBody.Children.Add(listHost);

        var filterFooter = new AvaloniaGrid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(12, 8, 12, 9),
        };
        var clear = FooterButton("Clear filter", colours, borderless: true);
        var cancel = FooterButton("Cancel", colours);
        var apply = FooterButton("Apply", colours, apply: true);
        filterFooter.Children.Add(clear);
        AvaloniaGrid.SetColumn(cancel, 2);
        filterFooter.Children.Add(cancel);
        AvaloniaGrid.SetColumn(apply, 3);
        filterFooter.Children.Add(apply);
        var filterFooterBorder = new Border
        {
            BorderBrush = colours.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = filterFooter,
        };
        DockPanel.SetDock(filterFooterBorder, Dock.Bottom);
        filterPane.Children.Add(filterFooterBorder);
        filterPane.Children.Add(filterBody);

        var summaryPane = new DockPanel { LastChildFill = true };
        var summaryBody = new StackPanel { Spacing = 8, Margin = new Thickness(12, 10, 12, 8) };
        var summaryList = new StackPanel { Spacing = 1 };
        foreach ((ColumnAggregate aggregate, string symbol, string label) in AggregateChoices)
        {
            bool active = state.Aggregates.TryGetValue(tableColumn, out var wanted) && wanted.Contains(aggregate);
            var row = new AvaloniaGrid
            {
                ColumnDefinitions = new ColumnDefinitions("30,*"),
                Children =
                {
                    new TextBlock { Text = symbol, FontSize = 10, FontWeight = FontWeight.Bold, TextAlignment = TextAlignment.Center, Foreground = colours.Accent },
                    new TextBlock { Text = label, FontSize = 10, Foreground = colours.Text },
                },
            };
            AvaloniaGrid.SetColumn(row.Children[1] as Control ?? row, 1);
            var checkBox = new CheckBox
            {
                Content = row,
                FontSize = 10,
                Padding = new Thickness(0),
                MinHeight = 26,
                VerticalContentAlignment = VerticalAlignment.Center,
                IsChecked = active,
                Tag = aggregate,
                Foreground = colours.Text,
                Template = checkTemplate,
            };
            checkBox.IsCheckedChanged += (_, _) => SetAggregate(tableColumn, aggregate, checkBox.IsChecked == true);
            summaryList.Children.Add(checkBox);
        }

        summaryBody.Children.Add(new Border
        {
            Background = colours.Background,
            BorderBrush = colours.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(2),
            Child = summaryList,
        });
        var summaryFooter = new AvaloniaGrid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(12, 8, 12, 9),
        };
        var done = FooterButton("Done", colours);
        done.MinWidth = 90;
        done.HorizontalAlignment = HorizontalAlignment.Right;
        AvaloniaGrid.SetColumn(done, 1);
        summaryFooter.Children.Add(done);
        var summaryFooterBorder = new Border
        {
            BorderBrush = colours.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = summaryFooter,
        };
        DockPanel.SetDock(summaryFooterBorder, Dock.Bottom);
        summaryPane.Children.Add(summaryFooterBorder);
        summaryPane.Children.Add(summaryBody);

        paneHost.Children.Add(filterPane);
        paneHost.Children.Add(summaryPane);
        IReadOnlyList<FilterOption> visibleOptions = [];

        void UpdateSelection()
        {
            int selected = options.Count(static option => option.IsSelected);
            string cap = truncated ? $" · list truncated to {FilterValueLimit:N0}" : string.Empty;
            selection.Text = $"{selected:N0} selected{cap}";
        }

        void RefreshList()
        {
            string query = search.Text?.Trim() ?? string.Empty;
            visibleOptions = options
                .Where(option => query.Length == 0 || option.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(FilterValueLimit)
                .ToList();
            list.ItemsSource = visibleOptions;
            // A definite height, not Min/MaxHeight alone: measured by a bare Popup with an
            // auto-height panel, the list's viewport came back empty and no item realized,
            // leaving an empty bordered box under a correct "N selected".
            list.Height = Math.Clamp(visibleOptions.Count * 22.0, 90, 230);
            listHost.Height = list.Height + 8;
            UpdateSelection();
        }

        void ShowTab(bool summary)
        {
            filterPane.IsVisible = !summary;
            summaryPane.IsVisible = summary;
            filterTab.BorderBrush = summary ? Brushes.Transparent : colours.Accent;
            filterTab.Foreground = summary ? colours.Muted : colours.Text;
            summaryTab.BorderBrush = summary ? colours.Accent : Brushes.Transparent;
            summaryTab.Foreground = summary ? colours.Text : colours.Muted;
        }

        RefreshList();
        search.TextChanged += (_, _) => RefreshList();
        ShowTab(summary: false);

        all.Click += (_, _) =>
        {
            foreach (FilterOption option in visibleOptions)
            {
                option.IsSelected = true;
            }

            RefreshList();
        };
        none.Click += (_, _) =>
        {
            foreach (FilterOption option in visibleOptions)
            {
                option.IsSelected = false;
            }

            RefreshList();
        };
        invert.Click += (_, _) =>
        {
            foreach (FilterOption option in visibleOptions)
            {
                option.IsSelected = !option.IsSelected;
            }

            RefreshList();
        };

        filterTab.Click += (_, _) => ShowTab(summary: false);
        summaryTab.Click += (_, _) => ShowTab(summary: true);

        filterFlyout?.Hide();
        var anchor = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Focusable = false,
            IsHitTestVisible = false,
            Width = rect.Width,
            Height = rect.Height,
        };
        VisualChildren.Add(anchor);
        LogicalChildren.Add(anchor);
        anchor.Measure(new Size(rect.Width, rect.Height));
        anchor.Arrange(new Rect(rect.X, rect.Y, rect.Width, rect.Height));
        filterAnchor = anchor;

        var flyout = new Flyout
        {
            Content = panel,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterTheme = FilterFlyoutTheme(),
        };
        filterFlyout = flyout;
        flyout.Closed += (_, _) =>
        {
            if (filterFlyout == flyout)
            {
                filterFlyout = null;
            }

            if (filterAnchor == anchor)
            {
                filterAnchor = null;
            }

            VisualChildren.Remove(anchor);
            LogicalChildren.Remove(anchor);
        };
        close.Click += (_, _) => flyout.Hide();
        cancel.Click += (_, _) => flyout.Hide();
        done.Click += (_, _) => flyout.Hide();
        clear.Click += (_, _) =>
        {
            SetColumnFilter(tableColumn, null);
            flyout.Hide();
        };
        apply.Click += (_, _) =>
        {
            string[] selected = options.Where(static option => option.IsSelected).Select(static option => option.Text).ToArray();
            if (selected.Length == 0 || selected.Length >= totalValues)
            {
                SetColumnFilter(tableColumn, null);
            }
            else
            {
                SetColumnFilter(tableColumn, selected);
            }

            flyout.Hide();
        };
        flyout.ShowAt(anchor);
        return flyout;
    }

    private static Button PanelButton(string text, Palette colours) => new()
    {
        Content = text,
        Background = colours.Background,
        BorderBrush = colours.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(3),
        Foreground = colours.Muted,
        Height = 24,
        Padding = new Thickness(7, 2),
        FontSize = 10,
        Focusable = false,
    };

    /// <summary>The flyout footers' buttons: production's 26 px, 10 px semibold row.</summary>
    private static Button FooterButton(string text, Palette colours, bool apply = false, bool borderless = false) => new()
    {
        Content = text,
        Background = apply ? colours.Accent : Brushes.Transparent,
        BorderBrush = apply ? colours.Accent : borderless ? Brushes.Transparent : colours.Line,
        BorderThickness = new Thickness(borderless ? 0 : 1),
        CornerRadius = new CornerRadius(3),
        Foreground = apply ? Brushes.White : colours.Muted,
        Height = 26,
        Padding = apply ? new Thickness(10, 0) : new Thickness(10, 2),
        FontSize = 10,
        FontWeight = FontWeight.SemiBold,
        Focusable = false,
    };

    /// <summary>The production filter row's check box: a 12 px square in a 14 px column with the
    /// label after it, replacing Fluent's much larger glyph so a value row stands 22 px tall.</summary>
    private static FuncControlTemplate<CheckBox> FilterCheckTemplate(Palette colours) =>
        new((box, _) =>
        {
            bool on = box.IsChecked == true;
            var glyph = new global::Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 2,5 L 4.5,7.5 L 9,2"),
                Stroke = colours.Background,
                StrokeThickness = 1.6,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(2),
                IsVisible = on,
            };
            var mark = new Border
            {
                Width = 12,
                Height = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Background = on ? colours.Accent : colours.Background,
                BorderBrush = on ? colours.Accent : colours.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Child = glyph,
            };
            var content = new ContentPresenter
            {
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = box.Content,
            };
            var row = new AvaloniaGrid
            {
                ColumnDefinitions = new ColumnDefinitions("14,*"),
                Background = Brushes.Transparent,
                Margin = new Thickness(2, 1),
                Children = { mark, content },
            };
            AvaloniaGrid.SetColumn(content, 1);
            box.IsCheckedChanged += (_, _) =>
            {
                bool now = box.IsChecked == true;
                mark.Background = now ? colours.Accent : colours.Background;
                mark.BorderBrush = now ? colours.Accent : colours.Line;
                glyph.IsVisible = now;
            };
            box.PointerEntered += (_, _) =>
            {
                if (box.IsChecked != true)
                {
                    mark.BorderBrush = colours.Accent;
                }
            };
            box.PointerExited += (_, _) =>
            {
                if (box.IsChecked != true)
                {
                    mark.BorderBrush = colours.Line;
                }
            };
            return row;
        });

    /// <summary>The production flyout presenter: no frame or padding of its own, the panel inside
    /// drawing both, and the same 480×640 limit.</summary>
    private static ControlTheme FilterFlyoutTheme()
    {
        var theme = new ControlTheme(typeof(FlyoutPresenter));
        theme.Setters.Add(new global::Avalonia.Styling.Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
        theme.Setters.Add(new global::Avalonia.Styling.Setter(TemplatedControl.PaddingProperty, new Thickness(0)));
        theme.Setters.Add(new global::Avalonia.Styling.Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        theme.Setters.Add(new global::Avalonia.Styling.Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(0)));
        theme.Setters.Add(new global::Avalonia.Styling.Setter(Layoutable.MaxWidthProperty, 480.0));
        theme.Setters.Add(new global::Avalonia.Styling.Setter(Layoutable.MaxHeightProperty, 640.0));
        return theme;
    }

    private sealed class FilterOption(string text, int count)
    {
        public string Text { get; } = text;

        public int Count { get; } = count;

        public bool IsSelected { get; set; }
    }

    /// <summary>The theme's brushes the grid draws with, read once per look: the production
    /// result grid's resource keys where a host defines them, its light and dark values otherwise.</summary>
    private sealed record Palette(
        IBrush Background, IBrush RowAlt, IBrush Header, IBrush Line, IBrush Text, IBrush Muted, IBrush Accent,
        IBrush Selection, IBrush SelectionInactive, IBrush ActiveTab, IBrush Danger, IPen CaretPen,
        IBrush Numeric, IBrush Temporal, IBrush BoolTrue, IBrush BoolFalse,
        IBrush NullText, IBrush NullBackground, IBrush NullBorder,
        IBrush TypeText, IBrush TypeNumeric, IBrush TypeTemporal, IBrush TypeBool,
        IBrush GroupLevel0, IBrush GroupLevel1, IBrush GroupLevel2, IBrush GroupText, IBrush GroupAggregate,
        IBrush GroupAccent, IBrush GroupGutter, IBrush SearchMatch, IBrush SearchCurrent,
        IBrush GroupChipBackground, IBrush GroupChipForeground, IBrush GroupingHint, IBrush GroupingPanel,
        IBrush TextCell, IBrush TypeTextBg, IBrush TypeNumericBg, IBrush TypeTemporalBg, IBrush TypeBoolBg)
    {
        public IBrush GroupGround(int level) => level switch
        {
            0 => GroupLevel0,
            1 => GroupLevel1,
            _ => GroupLevel2,
        };

        public IBrush Badge(ResultColumn column) => column.TypeCode switch
        {
            TypeCode.Boolean => TypeBool,
            TypeCode.DateTime => TypeTemporal,
            TypeCode.Decimal or TypeCode.Double or TypeCode.Single or
                TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
                TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => TypeNumeric,
            _ => TypeText,
        };

        public IBrush BadgeBackground(ResultColumn column) => column.TypeCode switch
        {
            TypeCode.Boolean => TypeBoolBg,
            TypeCode.DateTime => TypeTemporalBg,
            TypeCode.Decimal or TypeCode.Double or TypeCode.Single or
                TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
                TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => TypeNumericBg,
            _ => TypeTextBg,
        };

        public static Palette From(Control control)
        {
            bool dark = control.ActualThemeVariant == ThemeVariant.Dark;
            IBrush Brush(string key, string darkColor, string lightColor)
            {
                if (control.TryFindResource(key, control.ActualThemeVariant, out object? found) && found is IBrush brush)
                {
                    return brush;
                }

                return new SolidColorBrush(Color.Parse(dark ? darkColor : lightColor));
            }

            // Selection is the production brush itself, so selected cells read as in JustyBase;
            // the caret's accent outline marks the focused cell.
            IBrush selection = Brush("ResultGridSelectionBrush", "#094771", "#CFE1F5");
            IBrush selectionInactive = selection;
            IBrush text = Brush("ResultGridTextBrush", "#CCCCCC", "#1D252C");
            return new Palette(
                Brush("ResultGridBackgroundBrush", "#1E1E1E", "#FCFCFD"),
                Brush("ResultGridRowAltBrush", "#232323", "#F6F8FA"),
                Brush("ResultGridHeaderBrush", "#1E1E1F", "#E8ECEF"),
                Brush("ResultGridLineBrush", "#2D2D30", "#D7DEE4"),
                text,
                Brush("ResultGridMutedBrush", "#858585", "#5F6C76"),
                Brush("ResultGridAccentBrush", "#007ACC", "#2A6FB8"),
                selection,
                selectionInactive,
                Brush("ResultGridActiveTabBrush", "#163A52", "#DCEBFA"),
                Brush("ResultGridDangerBrush", "#F48771", "#B91C1C"),
                new Pen(Brush("ResultGridAccentBrush", "#007ACC", "#2A6FB8"), 1),
                Brush("ResultNumericBrush", "#86EFAC", "#15803D"),
                Brush("ResultTemporalBrush", "#D8B4FE", "#6D28D9"),
                Brush("ResultBooleanTrueBrush", "#22C55E", "#15803D"),
                Brush("ResultBoolFalseBrush", "#64748B", "#94A3B8"),
                Brush("ResultNullBrush", "#858585", "#64748B"),
                Brush("ResultNullBackgroundBrush", "#1A1A1A", "#F1F5F9"),
                Brush("ResultNullBorderBrush", "#4B5563", "#CBD5E1"),
                Brush("ResultTypeTextForegroundBrush", "#93C5FD", "#1D4ED8"),
                Brush("ResultTypeNumericForegroundBrush", "#86EFAC", "#166534"),
                Brush("ResultTypeTemporalForegroundBrush", "#D8B4FE", "#6D28D9"),
                Brush("ResultTypeBoolForegroundBrush", "#FCD34D", "#92400E"),
                Brush("ResultGroupLevel0Brush", "#383838", "#E4E4E4"),
                Brush("ResultGroupLevel1Brush", "#313131", "#ECECEC"),
                Brush("ResultGroupLevel2Brush", "#2B2B2B", "#F3F3F3"),
                Brush("ResultGroupForegroundBrush", "#EDEDED", "#141414"),
                Brush("ResultGroupAggregateForegroundBrush", "#A8A8A8", "#5C5C5C"),
                Brush("ResultGroupAccentBrush", "#60A5FA", "#2563EB"),
                Brush("ResultGroupGutterBrush", "#444444", "#D2D2D2"),
                Brush("ResultGridSelectionBrush", "#094771", "#CFE1F5"),
                Brush("ResultGridAccentBrush", "#007ACC", "#2A6FB8"),
                Brush("GroupChipBackgroundBrush", "#2D3D50", "#E8F1FB"),
                Brush("GroupChipForegroundBrush", "#9CDCFE", "#1D4ED8"),
                Brush("GroupingHintBrush", "#9A9A9A", "#616161"),
                Brush("SystemChromeLowColor", "#262626", "#F3F3F3"),
                Brush("ResultTextBrush", "#93C5FD", "#1D4ED8"),
                Brush("ResultTypeTextBackgroundBrush", "#263B82F6", "#1F1D4ED8"),
                Brush("ResultTypeNumericBackgroundBrush", "#2686EFAC", "#2434C759"),
                Brush("ResultTypeTemporalBackgroundBrush", "#268B5CF6", "#2428A745"),
                Brush("ResultTypeBoolBackgroundBrush", "#26F59E0B", "#29259E0B"));
        }
    }
}

/// <summary>A cell double-clicked: its display row, its table column and value, and the leaf's
/// table row index (-1 on a group header).</summary>
public sealed class CellDoubleTappedEventArgs(int row, int column, object? value, int sourceIndex) : EventArgs
{
    /// <summary>The display row that was double-clicked.</summary>
    public int Row { get; } = row;

    /// <summary>The cell's table column.</summary>
    public int Column { get; } = column;

    /// <summary>The cell's value: a leaf's field, a group header's label or aggregate text.</summary>
    public object? Value { get; } = value;

    /// <summary>The leaf's table row index, -1 on a group header.</summary>
    public int SourceIndex { get; } = sourceIndex;
}
