using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Models;
using TreeDataGridCore;
using TreeDataGridCore.Selection;

namespace JustyBase.Controls.ResultGrid;

public sealed partial class ResultGridControl
{
    // Auto-scroll while a selection drag hugs the viewport edge: within this distance
    // from an edge the grid keeps scrolling (faster the deeper the pointer presses past
    // the zone) and the selection follows the cells scrolling underneath the pointer.
    private const double DragScrollEdgeSize = 28;
    private const double DragScrollMaxStep = 16;
    private static readonly TimeSpan DragScrollInterval = TimeSpan.FromMilliseconds(16);

    private CellAddress? _activeCell;
    private CellAddress? _lastAnchor;
    private CellAddress? _contextCell;
    private bool _pointerActive;
    private bool _dragSelecting;
    private Point _dragStart;
    private CellAddress? _dragAnchor;
    private DispatcherTimer? _dragScrollTimer;
    private Point _dragPointer;
    private double _dragHeaderHeight;
    private TreeDataGridColumnHeader? _headerDragSource;
    private TreeDataGrid? _headerDragGrid;
    private TopLevel? _headerDragTop;
    private int _headerDragColumn = -1;
    private Point _headerDragStart;
    private Point? _headerDragStartTopLevel;
    private bool _headerDragActive;
    private int _headerClickCount;
    private List<CellAddress> _findMatches = [];
    private int _findIndex = -1;

    private readonly record struct CellAddress(int Row, int Column);

    public void ClearSelection()
    {
        CellSelection(_frozenSource)?.Clear();
        CellSelection(_dataSource)?.Clear();
        _activeCell = null;
        _lastAnchor = null;
        RaiseSelectionChanged();
    }

    private static ITreeDataGridCellSelectionModel<ResultGridRow>? CellSelection(
        TreeDataGridCore.FlatTreeDataGridSource<ResultGridRow>? source) =>
        source?.Selection as ITreeDataGridCellSelectionModel<ResultGridRow>;

    public IReadOnlyList<TableCellSelection> GetSelectedCells()
    {
        var cells = new HashSet<CellAddress>();
        AddSelectedCells(_frozenSource, _frozenGrid, cells);
        AddSelectedCells(_dataSource, _dataGrid, cells);

        return cells
            .OrderBy(static cell => cell.Row)
            .ThenBy(static cell => cell.Column)
            .Select(cell => new TableCellSelection(cell.Row, cell.Column, GetCellText(cell.Row, cell.Column)))
            .ToList();
    }

    private void AddSelectedCells(
        TreeDataGridCore.FlatTreeDataGridSource<ResultGridRow>? source,
        TreeDataGrid? grid,
        HashSet<CellAddress> cells)
    {
        if (CellSelection(source) is not { } selection)
        {
            return;
        }

        foreach (TreeDataGridCore.CellIndex index in selection.SelectedIndexes)
        {
            int column = ToUnifiedColumn(grid, index.ColumnIndex);
            if (column >= 0)
            {
                cells.Add(new CellAddress(RowIndex(index), column));
            }
        }
    }

    public IReadOnlyList<TableRow> GetSelectedRows()
    {
        var rows = new HashSet<TableRow>(ReferenceEqualityComparer.Instance);
        foreach (TableCellSelection cell in GetSelectedCells())
        {
            if (cell.Row >= 0 && cell.Row < _rows.Count && _rows[cell.Row].Row is { } row)
            {
                rows.Add(row);
            }
        }

        return [.. rows];
    }

    public TableRow? CurrentRow
    {
        get
        {
            CellAddress cell = GetActiveCell();
            return cell.Row >= 0 && cell.Row < _rows.Count ? _rows[cell.Row].Row : null;
        }
    }

    public int CurrentRowIndex => GetActiveCell().Row;

    public int CurrentColumnIndex => GetActiveCell().Column;

    public string BuildSelectionText(bool includeHeaders = false)
    {
        IReadOnlyList<TableCellSelection> selected = GetSelectedCells();
        if (selected.Count == 0)
        {
            return string.Empty;
        }

        int minRow = selected.Min(static cell => cell.Row);
        int maxRow = selected.Max(static cell => cell.Row);
        int minPosition = selected.Min(cell => DisplayPosition(cell.Column));
        int maxPosition = selected.Max(cell => DisplayPosition(cell.Column));

        var builder = new StringBuilder();
        if (includeHeaders)
        {
            for (int position = minPosition; position <= maxPosition; position++)
            {
                if (position > minPosition)
                {
                    builder.Append('\t');
                }

                builder.Append(GetColumnHeader(UnifiedAtDisplayPosition(position)));
            }

            builder.AppendLine();
        }

        for (int row = minRow; row <= maxRow; row++)
        {
            if (row < 0 || row >= _rows.Count || _rows[row].IsGroup)
            {
                continue;
            }

            for (int position = minPosition; position <= maxPosition; position++)
            {
                if (position > minPosition)
                {
                    builder.Append('\t');
                }

                builder.Append(GetCellRawText(row, UnifiedAtDisplayPosition(position)));
            }

            if (row < maxRow)
            {
                builder.AppendLine();
            }
        }

        return builder.ToString();
    }

    public string BuildCurrentRowText()
    {
        int row = GetActiveCell().Row;
        if (row < 0 || row >= _rows.Count || _rows[row].Row is null)
        {
            return string.Empty;
        }

        return string.Join('\t', _columns.Select(column => GetCellRawText(row, column.Index)));
    }

    /// <summary>Cell the context menu was opened on (-1 when it was opened on a header).</summary>
    public int ContextRowIndex => _contextCell?.Row ?? -1;

    /// <summary>Column the context menu was opened on (-1 when it was opened on a header).</summary>
    public int ContextColumnIndex => _contextCell?.Column ?? -1;

    /// <summary>Display text of one cell, used by "Copy cell value" / "Filter by this value".</summary>
    public string BuildCellText(int row, int column) => GetCellRawText(row, column);

    /// <summary>
    /// Builds the right-clicked row in one of the formats offered by the context menu.
    /// Hidden columns are skipped so the copy matches what the grid shows.
    /// </summary>
    public string BuildRowText(int row, ResultGridRowCopyFormat format)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Row is null)
        {
            return string.Empty;
        }

        TableRow tableRow = _rows[row].Row!;
        List<int> columns = [.. _columnOrder.Where(column => !_hiddenColumns.Contains(column))];
        if (columns.Count == 0)
        {
            return string.Empty;
        }

        string[] headers = [.. columns.Select(column => _columns[column].Header)];
        string[] values = [.. columns.Select(column => GetCellRawText(row, column))];

        switch (format)
        {
            case ResultGridRowCopyFormat.Tsv:
                return string.Join('\t', values);

            case ResultGridRowCopyFormat.Markdown:
                {
                    var text = new StringBuilder();
                    text.Append("| ").Append(string.Join(" | ", headers.Select(EscapeMarkdown))).Append(" |\n");
                    text.Append("| ").Append(string.Join(" | ", headers.Select(static _ => "---"))).Append(" |\n");
                    text.Append("| ").Append(string.Join(" | ", values.Select(EscapeMarkdown))).Append(" |");
                    return text.ToString();
                }

            case ResultGridRowCopyFormat.Json:
                {
                    var text = new StringBuilder();
                    text.Append("{\n");
                    for (int index = 0; index < columns.Count; index++)
                    {
                        text.Append("  ").Append(JsonString(headers[index])).Append(": ")
                            .Append(JsonValue(tableRow.Fields[columns[index]]));
                        text.Append(index < columns.Count - 1 ? "," : string.Empty).Append('\n');
                    }

                    text.Append('}');
                    return text.ToString();
                }

            case ResultGridRowCopyFormat.SqlInsert:
                {
                    string names = string.Join(", ", headers.Select(header => $"\"{header.Replace("\"", "\"\"")}\""));
                    string literals = string.Join(", ", columns.Select(column => SqlLiteral(tableRow.Fields[column])));
                    return $"INSERT INTO <table> ({names}) VALUES ({literals});";
                }

            default:
                return string.Empty;
        }
    }

    private static string EscapeMarkdown(string value) =>
        value.Replace("|", "\\|").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');

    // Hand-written JSON escaping keeps these actions source-generated/AOT-safe without
    // pulling reflection-based JsonSerializer metadata for arbitrary field types.
    private static string JsonString(string value)
    {
        var text = new StringBuilder(value.Length + 2).Append('"');
        foreach (char character in value)
        {
            switch (character)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                default:
                    if (character < ' ')
                    {
                        text.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        text.Append(character);
                    }

                    break;
            }
        }

        return text.Append('"').ToString();
    }

    private static string JsonValue(object? value) => value switch
    {
        null => "null",
        bool boolean => boolean ? "true" : "false",
        string text => JsonString(text),
        DateTime dateTime => JsonString(dateTime.ToString("O", CultureInfo.InvariantCulture)),
        DateTimeOffset offset => JsonString(offset.ToString("O", CultureInfo.InvariantCulture)),
        byte[] bytes => "[" + string.Join(",", bytes.Select(static b => b.ToString(CultureInfo.InvariantCulture))) + "]",
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal =>
            Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
        _ => JsonString(value.ToString() ?? string.Empty),
    };

    private static string SqlLiteral(object? value)
    {
        if (ResultGridColumn.IsNull(value))
        {
            return "NULL";
        }

        return value switch
        {
            null => "NULL",
            bool boolean => boolean ? "TRUE" : "FALSE",
            byte[] bytes => "X'" + Convert.ToHexString(bytes) + "'",
            DateTime dateTime => "'" + dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                .Replace("'", "''") + "'",
            byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal =>
                Convert.ToString(value, CultureInfo.InvariantCulture) ?? "NULL",
            _ => "'" + (value.ToString() ?? string.Empty).Replace("'", "''") + "'",
        };
    }

    private string GetColumnHeader(int column) =>
        column >= 0 && column < _columns.Count ? _columns[column].Header : string.Empty;

    private string GetCellText(int row, int column)
    {
        if (row < 0 || row >= _rows.Count)
        {
            return string.Empty;
        }

        ResultGridRow item = _rows[row];
        if (item.IsGroup)
        {
            return item.GroupLabel;
        }

        return item.Row is not null && column >= 0 && column < _columns.Count
            ? _columns[column].Format(item.Row.Fields[column])
            : string.Empty;
    }

    private string GetCellRawText(int row, int column)
    {
        if (row < 0 || row >= _rows.Count || _rows[row].Row is null ||
            column < 0 || column >= _columns.Count)
        {
            return string.Empty;
        }

        object? value = _rows[row].Row!.Fields[column];
        return ResultGridColumn.IsNull(value) ? string.Empty : _columns[column].Format(value);
    }

    private static int RowIndex(TreeDataGridCore.CellIndex index) =>
        index.RowIndex.Count > 0 ? index.RowIndex[0] : 0;

    private List<int> GridColumns(TreeDataGrid? grid) =>
        ReferenceEquals(grid, _frozenGrid) ? _pinnedColumns : _dataColumns;

    private int ToUnifiedColumn(TreeDataGrid? grid, int localColumn)
    {
        List<int> columns = GridColumns(grid);
        return localColumn >= 0 && localColumn < columns.Count ? columns[localColumn] : -1;
    }

    private int ToLocalColumn(TreeDataGrid? grid, int unifiedColumn) =>
        GridColumns(grid).IndexOf(unifiedColumn);

    private TreeDataGrid? GridForColumn(int unifiedColumn) =>
        _pinnedColumns.Contains(unifiedColumn) ? _frozenGrid : _dataGrid;

    private CellAddress GetActiveCell()
    {
        if (_activeCell is { } active && active.Row < _rows.Count && active.Column >= 0)
        {
            return ClampCell(active);
        }

        if (SelectionCell(_frozenSource, _frozenGrid) is { } frozen)
        {
            return ClampCell(frozen);
        }

        if (SelectionCell(_dataSource, _dataGrid) is { } data)
        {
            return ClampCell(data);
        }

        return new CellAddress(0, _columnOrder.Count > 0 ? _columnOrder[0] : 0);
    }

    private CellAddress? SelectionCell(
        TreeDataGridCore.FlatTreeDataGridSource<ResultGridRow>? source,
        TreeDataGrid? grid)
    {
        if (CellSelection(source) is not { } selection ||
            selection.SelectedIndex.ColumnIndex < 0 ||
            selection.SelectedIndex.RowIndex.Count == 0)
        {
            return null;
        }

        int column = ToUnifiedColumn(grid, selection.SelectedIndex.ColumnIndex);
        return column >= 0
            ? new CellAddress(RowIndex(selection.SelectedIndex), column)
            : null;
    }

    private CellAddress ClampCell(CellAddress cell) =>
        new(
            Math.Clamp(cell.Row, 0, Math.Max(0, _rows.Count - 1)),
            Math.Clamp(cell.Column, 0, Math.Max(0, _columns.Count - 1)));

    private void BringCellIntoView(CellAddress cell)
    {
        TreeDataGrid? grid = GridForColumn(cell.Column);
        if (grid is null)
        {
            return;
        }

        int localColumn = ToLocalColumn(grid, cell.Column);
        if (localColumn >= 0)
        {
            grid.ColumnHeadersPresenter?.BringIntoView(localColumn);
        }

        grid.RowsPresenter?.BringIntoView(cell.Row);
        grid.Focus();
    }

    private static bool IsEditing(TreeDataGrid grid) =>
        grid.GetVisualDescendants().OfType<TreeDataGridCell>().Any(static cell => cell.IsEditing);

    private void OnCellPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not TreeDataGrid grid)
        {
            return;
        }

        var pointer = e.GetCurrentPoint(grid);
        if (!pointer.Properties.IsLeftButtonPressed && !pointer.Properties.IsRightButtonPressed)
        {
            return;
        }

        if (FindAncestor<TreeDataGridColumnHeader>(e.Source) is { } header &&
            CanReorderHeader(grid, header) &&
            FindAncestor<Thumb>(e.Source) is null &&
            !IsHeaderFilterSource(e.Source))
        {
            _contextCell = null;
            _headerDragSource = header;
            _headerDragGrid = grid;
            _headerDragColumn = ToUnifiedColumn(grid, header.ColumnIndex);
            _headerDragStart = e.GetPosition(this);
            _headerDragStartTopLevel = TopLevel.GetTopLevel(this) is { } topLevel
                ? e.GetPosition(topLevel)
                : null;
            _headerDragActive = false;
            // The double-click inserts the column name; the release that follows the second
            // press must not flip the sort again like a separate header click would.
            _headerClickCount = e.ClickCount;
            AttachHeaderDragTracking();
            return;
        }

        if (!TryGetCellAddress(grid, e, out CellAddress address, out TreeDataGridCell? cell))
        {
            _contextCell = null;
            return;
        }

        _activeCell = address;
        _contextCell = address;

        if (IsGroupExpanderSource(e.Source))
        {
            _lastAnchor = address;
            return;
        }

        if (pointer.Properties.IsRightButtonPressed)
        {
            // A context-menu click must not disturb the current rectangle: the user is
            // opening actions for the selection, not replacing it with one cell.
            return;
        }

        e.Handled = true;
        e.Pointer.Capture(grid);
        _pointerActive = true;
        _dragStart = e.GetPosition(this);
        _dragSelecting = false;
        _dragAnchor = address;
        _dragPointer = _dragStart;
        _dragHeaderHeight = GetHeaderHeight(grid);

        cell?.Focus();

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _lastAnchor is { } anchor)
        {
            ApplyRange(anchor, address);
            return;
        }

        _lastAnchor = address;
        ApplyRange(address, address);
    }

    private void OnCellPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not TreeDataGrid grid || !_pointerActive || _dragAnchor is not { } anchor)
        {
            return;
        }

        if (!e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _dragPointer = e.GetPosition(this);
        Vector delta = e.GetPosition(this) - _dragStart;
        if (!_dragSelecting && Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
        {
            return;
        }

        if (!TryGetCellAddressAnywhere(e, out CellAddress current))
        {
            return;
        }

        _dragSelecting = true;
        EnsureDragScrollTimer();
        ApplyRange(anchor, current);
        _activeCell = current;
        e.Handled = true;
    }

    private void OnCellPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not TreeDataGrid owner || !_pointerActive)
        {
            return;
        }

        _pointerActive = false;
        _dragAnchor = null;
        _dragSelecting = false;
        StopDragScroll();
        e.Pointer.Capture(null);
        e.Handled = true;
        owner.Focus();
        RaiseSelectionChanged();
    }

    private void OnCellPointerCaptureLost(object? sender, PointerEventArgs e)
    {
        if (!_pointerActive)
        {
            return;
        }

        _pointerActive = false;
        _dragAnchor = null;
        _dragSelecting = false;
        StopDragScroll();
        RaiseSelectionChanged();
    }

    private static bool IsGroupExpanderSource(object? source) =>
        FindAncestor<ToggleButton>(source) is { Name: GroupExpanderName };

    private static bool IsHeaderFilterSource(object? source) =>
        FindAncestor<Button>(source) is { Name: FilterButtonName or PinButtonName or GroupButtonName };

    private static T? FindAncestor<T>(object? source)
        where T : Visual
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is T match)
            {
                return match;
            }
        }

        return null;
    }

    private bool CanReorderHeader(TreeDataGrid grid, TreeDataGridColumnHeader header) =>
        ToUnifiedColumn(grid, header.ColumnIndex) >= 0;

    private void AttachHeaderDragTracking()
    {
        DetachHeaderDragTracking();
        _headerDragTop = TopLevel.GetTopLevel(this);
        if (_headerDragTop is null)
        {
            return;
        }

        _headerDragTop.AddHandler(PointerMovedEvent, OnHeaderDragMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _headerDragTop.AddHandler(PointerReleasedEvent, OnHeaderDragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void DetachHeaderDragTracking()
    {
        HideDragGhost();
        if (_headerDragTop is null)
        {
            return;
        }

        _headerDragTop.RemoveHandler(PointerMovedEvent, OnHeaderDragMoved);
        _headerDragTop.RemoveHandler(PointerReleasedEvent, OnHeaderDragReleased);
        _headerDragTop = null;
    }

    private void ShowDragGhost(int column, PointerEventArgs e)
    {
        if (_dragPopup is null || _dragGhostText is null ||
            TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        _dragGhostText.Text = GetColumnHeader(column);
        // Anchor the popup to the window (not this clipped UserControl) so the label can be
        // positioned anywhere in it, including over the GROUP BY panel.
        _dragPopup.PlacementTarget = topLevel;
        _dragPopup.PlacementRect = new Rect(e.GetPosition(topLevel), new Size(1, 1));
        _dragPopup.IsOpen = true;
    }

    private void MoveDragGhost(PointerEventArgs e)
    {
        if (_dragPopup is null || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        // A PlacementRect change re-runs popup positioning, so the label follows the cursor
        // on every move. PlacementMode.Pointer would freeze it at its opening position.
        _dragPopup.PlacementRect = new Rect(e.GetPosition(topLevel), new Size(1, 1));
    }

    private void HideDragGhost()
    {
        if (_dragPopup is not null)
        {
            _dragPopup.IsOpen = false;
        }
    }

    private void OnHeaderDragMoved(object? sender, PointerEventArgs e)
    {
        if (_headerDragColumn < 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Point position = e.GetPosition(this);
        Vector delta = position - _headerDragStart;
        if (!_headerDragActive && Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
        {
            return;
        }

        bool starting = !_headerDragActive;
        _headerDragActive = true;
        if (starting)
        {
            ShowDragGhost(_headerDragColumn, e);
            HeaderDragStarted?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            MoveDragGhost(e);
        }

        // Raised on every move, including the first one, so the host can light up the
        // drop target as soon as the pointer enters it rather than only on release.
        // UpwardDistance is measured in top-level pixels, so revealing a panel above
        // the grid (which shifts the grid down) does not count as an upward move.
        Point topLevelPosition = _headerDragTop is { } topLevel
            ? e.GetPosition(topLevel)
            : position;
        double upward = _headerDragStartTopLevel is { } startTop
            ? startTop.Y - topLevelPosition.Y
            : 0;
        HeaderDragMoved?.Invoke(this, new ResultGridHeaderDragEventArgs(position, topLevelPosition, upward));

        e.Handled = true;
    }

    private void OnHeaderDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_headerDragColumn < 0)
        {
            DetachHeaderDragTracking();
            return;
        }

        bool wasDragging = _headerDragActive;
        int clickCount = _headerClickCount;
        int column = _headerDragColumn;
        TreeDataGrid? sourceGrid = _headerDragGrid;
        TreeDataGridColumnHeader? header = _headerDragSource;
        Point position = e.GetPosition(this);

        DetachHeaderDragTracking();
        _headerDragSource = null;
        _headerDragGrid = null;
        _headerDragColumn = -1;
        _headerDragStartTopLevel = null;
        _headerDragActive = false;
        _headerClickCount = 0;

        if (!wasDragging)
        {
            // A plain press/release sorts the column, exactly like clicking the old grid header.
            // The event stays unhandled so the pointer device completes its normal release path.
            // The second press of a double-click reports ClickCount=2 and inserts the column
            // name in the active SQL document instead of toggling the sort back.
            if (IsWithinHeader(header, position))
            {
                if (clickCount > 1)
                {
                    RaiseColumnHeaderDoubleTapped(column);
                }
                else
                {
                    ToggleSort(column);
                }
            }

            return;
        }

        // The view decides whether the drop landed on the grouping panel. The grid handles
        // header-to-header drops itself, so both gestures share one pointer tracking pass.
        ColumnHeaderDropped?.Invoke(this, new ResultGridColumnDroppedEventArgs(column, position));

        if (sourceGrid is not null &&
            TryFindHeaderAt(position, out TreeDataGrid targetGrid, out TreeDataGridColumnHeader targetHeader) &&
            ReferenceEquals(targetGrid, sourceGrid))
        {
            int targetColumn = ToUnifiedColumn(targetGrid, targetHeader.ColumnIndex);
            if (targetColumn >= 0)
            {
                MoveColumnTo(column, targetColumn);
            }
        }

        // Raised last so the host can still measure the drop target while handling the drop.
        HeaderDragEnded?.Invoke(this, EventArgs.Empty);
    }

    private bool IsWithinHeader(TreeDataGridColumnHeader? header, Point position) =>
        header is not null &&
        header.TranslatePoint(default, this) is { } origin &&
        new Rect(origin, header.Bounds.Size).Contains(position);

    private void RaiseColumnHeaderDoubleTapped(int columnIndex)
    {
        if (columnIndex >= 0 && columnIndex < _columns.Count)
        {
            ColumnHeaderDoubleTapped?.Invoke(this, _columns[columnIndex].Header);
        }
    }

    private bool TryFindHeaderAt(
        Point position,
        out TreeDataGrid grid,
        out TreeDataGridColumnHeader header)
    {
        // Bounds lookup instead of InputHitTest: a header's empty area is not hit-testable when
        // its background brush is unresolved, and a drop must still land on the column it covers.
        foreach (TreeDataGrid? candidate in new[] { _frozenGrid, _dataGrid })
        {
            if (candidate is null || !candidate.IsVisible)
            {
                continue;
            }

            foreach (TreeDataGridColumnHeader item in candidate.GetVisualDescendants()
                         .OfType<TreeDataGridColumnHeader>())
            {
                if (item.ColumnIndex < 0 || item.Bounds.Width <= 0)
                {
                    continue;
                }

                Point? origin = item.TranslatePoint(default, this);
                if (origin is { } point && new Rect(point, item.Bounds.Size).Contains(position))
                {
                    grid = candidate;
                    header = item;
                    return true;
                }
            }
        }

        grid = null!;
        header = null!;
        return false;
    }

    private bool TryGetCellAddress(
        TreeDataGrid grid,
        PointerEventArgs e,
        out CellAddress address,
        out TreeDataGridCell? cell)
    {
        if (e.Source is Control source && grid.TryGetCell(source, out cell))
        {
            address = new CellAddress(cell.RowIndex, ToUnifiedColumn(grid, cell.ColumnIndex));
            return true;
        }

        if (grid.InputHitTest(e.GetPosition(grid)) is Control hit && grid.TryGetCell(hit, out cell))
        {
            address = new CellAddress(cell.RowIndex, ToUnifiedColumn(grid, cell.ColumnIndex));
            return true;
        }

        address = default;
        cell = null;
        return false;
    }

    private bool TryGetCellAddressAnywhere(PointerEventArgs e, out CellAddress address) =>
        TryGetCellAddressAt(e.GetPosition(this), clampToViewport: false, out address);

    private bool TryGetCellAddressAt(Point pointInThis, bool clampToViewport, out CellAddress address)
    {
        foreach (TreeDataGrid? grid in new[] { _frozenGrid, _dataGrid })
        {
            if (grid is null)
            {
                continue;
            }

            Point point = this.TranslatePoint(pointInThis, grid) ?? new Point(-1, -1);
            if (clampToViewport)
            {
                // While auto-scrolling the held pointer may sit outside the grid; clamp it
                // to the viewport (below the header) so the edge cell stays selected.
                // A collapsed/unlaid-out grid (closed results pane, tiny window) has no
                // clampable area: Math.Clamp would throw because min (header) > max (height).
                double width = grid.Bounds.Width;
                double height = grid.Bounds.Height;
                if (width <= 0 || height <= _dragHeaderHeight)
                {
                    continue;
                }

                point = new Point(
                    Math.Clamp(point.X, 0, width),
                    Math.Clamp(point.Y, _dragHeaderHeight, height));
            }

            if (point.X >= 0 && point.Y >= 0 &&
                point.X <= grid.Bounds.Width && point.Y <= grid.Bounds.Height &&
                grid.InputHitTest(point) is Control hit &&
                grid.TryGetCell(hit, out TreeDataGridCell? cell))
            {
                address = new CellAddress(cell.RowIndex, ToUnifiedColumn(grid, cell.ColumnIndex));
                return true;
            }
        }

        address = default;
        return false;
    }

    private static double GetHeaderHeight(TreeDataGrid grid) =>
        grid.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
            .Select(static header => header.Bounds.Height)
            .DefaultIfEmpty(24)
            .Max();

    private void EnsureDragScrollTimer()
    {
        _dragScrollTimer ??= CreateDragScrollTimer();
        if (!_dragScrollTimer.IsEnabled)
        {
            _dragScrollTimer.Start();
        }
    }

    private DispatcherTimer CreateDragScrollTimer()
    {
        var timer = new DispatcherTimer { Interval = DragScrollInterval };
        timer.Tick += OnDragScrollTimerTick;
        return timer;
    }

    private void StopDragScroll() => _dragScrollTimer?.Stop();

    private void OnDragScrollTimerTick(object? sender, EventArgs e)
    {
        if (!_pointerActive || _dragAnchor is not { } anchor || _dataScroll is null)
        {
            StopDragScroll();
            return;
        }

        (double dx, double dy) = ComputeDragScrollDelta();
        if (dx == 0 && dy == 0)
        {
            return;
        }

        Vector offset = _dataScroll.Offset;
        var target = new Vector(
            ClampScrollOffset(offset.X + dx, _dataScroll.Extent.Width - _dataScroll.Viewport.Width),
            ClampScrollOffset(offset.Y + dy, _dataScroll.Extent.Height - _dataScroll.Viewport.Height));
        if (target == offset)
        {
            return;
        }

        // Setting the data scroll offset syncs the frozen grid (Y) and summary (X)
        // through their ScrollChanged handlers.
        _dataScroll.Offset = target;
        _frozenGrid?.UpdateLayout();
        _dataGrid?.UpdateLayout();

        if (TryGetCellAddressAt(_dragPointer, clampToViewport: true, out CellAddress current))
        {
            _dragSelecting = true;
            ApplyRange(anchor, current);
            _activeCell = current;
        }
    }

    private (double X, double Y) ComputeDragScrollDelta()
    {
        double dx = 0;
        double dy = 0;
        foreach (TreeDataGrid? grid in new[] { _frozenGrid, _dataGrid })
        {
            if (grid is null || !grid.IsVisible || this.TranslatePoint(_dragPointer, grid) is not { } point)
            {
                continue;
            }

            double width = grid.Bounds.Width;
            double height = grid.Bounds.Height;
            if (point.X >= -DragScrollEdgeSize && point.X <= width + DragScrollEdgeSize)
            {
                double bottomSpeed = DragEdgeSpeed(height - point.Y);
                if (bottomSpeed > 0)
                {
                    dy = Math.Max(dy, bottomSpeed);
                }

                double topSpeed = DragEdgeSpeed(point.Y - _dragHeaderHeight);
                if (topSpeed > 0)
                {
                    dy = Math.Min(dy, -topSpeed);
                }
            }

            // Only the data grid scrolls horizontally; the frozen grid is pinned.
            if (grid == _dataGrid &&
                point.Y >= -DragScrollEdgeSize && point.Y <= height + DragScrollEdgeSize)
            {
                double rightSpeed = DragEdgeSpeed(width - point.X);
                if (rightSpeed > 0)
                {
                    dx = Math.Max(dx, rightSpeed);
                }

                double leftSpeed = DragEdgeSpeed(point.X);
                if (leftSpeed > 0)
                {
                    dx = Math.Min(dx, -leftSpeed);
                }
            }
        }

        return (dx, dy);
    }

    private static double DragEdgeSpeed(double distanceFromEdge)
    {
        double penetration = DragScrollEdgeSize - distanceFromEdge;
        if (penetration <= 0)
        {
            return 0;
        }

        double speed = Math.Min(penetration, DragScrollEdgeSize) / DragScrollEdgeSize * DragScrollMaxStep;
        return Math.Max(speed, 1);
    }

    private static double ClampScrollOffset(double value, double max) =>
        Math.Clamp(value, 0, Math.Max(0, max));

    private void ApplyRange(CellAddress anchor, CellAddress current)
    {
        int rowStart = Math.Min(anchor.Row, current.Row);
        int rowCount = Math.Abs(anchor.Row - current.Row) + 1;
        int first = Math.Min(DisplayPosition(anchor.Column), DisplayPosition(current.Column));
        int last = Math.Max(DisplayPosition(anchor.Column), DisplayPosition(current.Column));
        if (first < 0 || last < first)
        {
            return;
        }

        CellSelection(_frozenSource)?.Clear();
        CellSelection(_dataSource)?.Clear();

        int pinnedCount = _pinnedColumns.Count;
        int frozenStart = Math.Max(first, 0);
        int frozenEnd = Math.Min(last, pinnedCount - 1);
        if (frozenStart <= frozenEnd && CellSelection(_frozenSource) is { } frozenSelection)
        {
            frozenSelection.SetSelectedRange(
                new TreeDataGridCore.CellIndex(frozenStart, new TreeDataGridCore.IndexPath(rowStart)),
                frozenEnd - frozenStart + 1,
                rowCount);
        }

        int dataStart = Math.Max(first, pinnedCount) - pinnedCount;
        int dataEnd = Math.Min(last, _columnOrder.Count - 1) - pinnedCount;
        if (dataStart <= dataEnd && CellSelection(_dataSource) is { } dataSelection)
        {
            dataSelection.SetSelectedRange(
                new TreeDataGridCore.CellIndex(dataStart, new TreeDataGridCore.IndexPath(rowStart)),
                dataEnd - dataStart + 1,
                rowCount);
        }
    }

    private int DisplayPosition(int unifiedColumn)
    {
        int pinned = _pinnedColumns.IndexOf(unifiedColumn);
        if (pinned >= 0)
        {
            return pinned;
        }

        int data = _dataColumns.IndexOf(unifiedColumn);
        return data >= 0 ? _pinnedColumns.Count + data : -1;
    }

    private int UnifiedAtDisplayPosition(int position) =>
        position >= 0 && position < _columnOrder.Count ? _columnOrder[position] : -1;

    private void OnCellKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TreeDataGrid grid || _rows.Count == 0 || _columnOrder.Count == 0)
        {
            return;
        }

        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (control && e.Key == Key.C)
        {
            if (!IsEditing(grid))
            {
                _ = CopySelectionAsync();
                e.Handled = true;
            }

            return;
        }

        if (control && e.Key == Key.A && !IsEditing(grid))
        {
            ApplyRange(new CellAddress(0, _columnOrder[0]), new CellAddress(_rows.Count - 1, _columnOrder[^1]));
            e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down) || IsEditing(grid))
        {
            return;
        }

        CellAddress current = GetActiveCell();
        int position = Math.Max(0, DisplayPosition(current.Column));
        bool jump = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        int nextPosition = (e.Key, jump) switch
        {
            (Key.Left, true) => 0,
            (Key.Right, true) => _columnOrder.Count - 1,
            (Key.Left, false) => position - 1,
            (Key.Right, false) => position + 1,
            _ => position,
        };
        nextPosition = Math.Clamp(nextPosition, 0, _columnOrder.Count - 1);

        CellAddress target = (e.Key, jump) switch
        {
            (Key.Up, true) => new CellAddress(0, current.Column),
            (Key.Down, true) => new CellAddress(_rows.Count - 1, current.Column),
            (Key.Up, false) => new CellAddress(current.Row - 1, current.Column),
            (Key.Down, false) => new CellAddress(current.Row + 1, current.Column),
            _ => new CellAddress(current.Row, UnifiedAtDisplayPosition(nextPosition)),
        };

        target = ClampCell(target);
        bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        CellAddress anchor = extend ? ClampCell(_lastAnchor ?? current) : target;

        ApplyRange(anchor, target);
        if (!extend)
        {
            _lastAnchor = target;
        }

        _activeCell = target;
        BringCellIntoView(target);
        RaiseSelectionChanged();
        e.Handled = true;
    }

    private void OnCellDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not TreeDataGrid grid || !TryGetCellAddress(grid, e, out CellAddress address, out _))
        {
            return;
        }

        if (address.Row < 0 || address.Row >= _rows.Count || _rows[address.Row].Row is null)
        {
            return;
        }

        _activeCell = address;
        string text = GetCellRawText(address.Row, address.Column);
        CellDoubleTapped?.Invoke(this, new ResultGridCellEventArgs(_rows[address.Row].Row!, address.Column, text));
    }

    /// <summary>
    /// Resolves the cell under a double tap. The tap event carries no cell source because the grid
    /// captures the pointer on the first press, so the position is hit-tested explicitly; the
    /// event source is only used when it already is a cell.
    /// </summary>
    private bool TryGetCellAddress(
        TreeDataGrid grid,
        TappedEventArgs e,
        out CellAddress address,
        out TreeDataGridCell? cell)
    {
        if (e.Source is Control source && grid.TryGetCell(source, out cell))
        {
            address = new CellAddress(cell.RowIndex, ToUnifiedColumn(grid, cell.ColumnIndex));
            return true;
        }

        Point point = e.GetPosition(grid);
        if (point.X >= 0 && point.Y >= 0 &&
            point.X <= grid.Bounds.Width && point.Y <= grid.Bounds.Height &&
            grid.InputHitTest(point) is Control hit &&
            grid.TryGetCell(hit, out cell))
        {
            address = new CellAddress(cell.RowIndex, ToUnifiedColumn(grid, cell.ColumnIndex));
            return true;
        }

        address = default;
        cell = null;
        return false;
    }

    private void RaiseSelectionChanged() => SelectionChanged?.Invoke(this, EventArgs.Empty);

    public async Task CopySelectionAsync()
    {
        string text = BuildSelectionText();
        if (text.Length == 0)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            using var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText(text));
            await clipboard.SetDataAsync(data);
        }
    }

    // ------------------------------------------------------------------
    // Find (Ctrl+F highlight-and-navigate replacement)
    // ------------------------------------------------------------------

    public int Find(string? query, bool forward = true)
    {
        string text = query?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            _findMatches = [];
            _findIndex = -1;
            return 0;
        }

        _findMatches = [];
        // Find searches every data row, so grouped results are expanded first; otherwise
        // collapsed groups would hide their rows from the match list.
        if (_groupColumns.Count > 0)
        {
            ExpandAll();
        }

        for (int row = 0; row < _rows.Count; row++)
        {
            if (_rows[row].Row is null)
            {
                continue;
            }

            for (int column = 0; column < _columns.Count; column++)
            {
                string value = GetCellRawText(row, column);
                if (value.Contains(text, StringComparison.OrdinalIgnoreCase))
                {
                    _findMatches.Add(new CellAddress(row, column));
                }
            }
        }

        if (_findMatches.Count == 0)
        {
            _findIndex = -1;
            return 0;
        }

        _findIndex = forward
            ? (_findIndex + 1 + _findMatches.Count) % _findMatches.Count
            : (_findIndex - 1 + _findMatches.Count) % _findMatches.Count;
        CellAddress match = _findMatches[_findIndex];
        _activeCell = match;
        _lastAnchor = match;
        ApplyRange(match, match);
        BringCellIntoView(match);
        RaiseSelectionChanged();
        return _findMatches.Count;
    }

    public void ClearFind()
    {
        _findMatches = [];
        _findIndex = -1;
    }

    public int CurrentFindIndex => _findIndex;

    public int FindMatchCount => _findMatches.Count;
}

public sealed class ResultGridCellEventArgs(TableRow row, int columnIndex, string text) : EventArgs
{
    public TableRow Row { get; } = row;

    public int ColumnIndex { get; } = columnIndex;

    public string Text { get; } = text;
}

public readonly record struct TableCellSelection(int Row, int Column, string Text);

public sealed class ResultGridColumnDroppedEventArgs(int columnIndex, Point position) : EventArgs
{
    public int ColumnIndex { get; } = columnIndex;

    /// <summary>Drop position relative to the <see cref="ResultGridControl"/>.</summary>
    public Point Position { get; } = position;
}

public sealed class ResultGridHeaderDragEventArgs(
    Point position,
    Point topLevelPosition,
    double upwardDistance) : EventArgs
{
    /// <summary>Pointer position relative to the <see cref="ResultGridControl"/>.</summary>
    public Point Position { get; } = position;

    /// <summary>Pointer position relative to the window, stable across layout shifts.</summary>
    public Point TopLevelPosition { get; } = topLevelPosition;

    /// <summary>
    /// How far the pointer moved up since the header was pressed, in top-level pixels.
    /// Positive values mean an upward drag.
    /// </summary>
    public double UpwardDistance { get; } = upwardDistance;
}
