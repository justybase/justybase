using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Models;
using GridRow = JustyBase.GridEngine.ResultGridRow;

namespace JustyBase.Controls.ResultGrid;

/// <summary>
/// The result panel's public surface, backed by the owner-drawn <see cref="CellGrid"/>.
/// <see cref="CellGrid"/> owns the rendered view (sort, filters, grouping, selection, find
/// highlights); this class keeps the production contracts around it: the typed column metadata,
/// the clipboard's raw-value rules, the context-menu target, the status line and the row/column
/// lookup used by the row-details panel.
/// </summary>
public sealed class ResultGridControl : UserControl, IDisposable
{
    private readonly CellGrid _cellGrid;
    private readonly List<ResultGridColumn> _columns = [];
    private readonly List<(int Row, int Column)> _findMatches = [];
    private IReadOnlyList<TableRow> _baseRows = [];
    private TableOfSqlResults? _table;
    private string _lastAction = string.Empty;
    private int _lastBuildMs;
    private int _findIndex = -1;
    private bool _suspendRefresh;
    private bool _disposed;

    public ResultGridControl()
    {
        _cellGrid = new CellGrid { UseBuiltInMenu = false };
        TextElement.SetFontFamily(
            _cellGrid,
            new FontFamily("avares://JustyBase/Assets/Fonts/JetBrainsMono-Regular.ttf#JetBrains Mono"));
        TextElement.SetFontSize(_cellGrid, 12);
        _cellGrid.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        _cellGrid.CellDoubleTapped += OnCellDoubleTapped;
        _cellGrid.ColumnHeaderDoubleTapped += (_, header) =>
            ColumnHeaderDoubleTapped?.Invoke(this, header);
        _cellGrid.StatusChanged += (_, text) => StatusChanged?.Invoke(this, text);
        _cellGrid.FilterChanged += (_, _) => FilterChanged?.Invoke(this, EventArgs.Empty);
        _cellGrid.GroupingChanged += (_, _) => GroupingChanged?.Invoke(this, EventArgs.Empty);
        _cellGrid.ViewRebuilt += (_, _) =>
        {
            _lastBuildMs = (int)_cellGrid.LastBuildMilliseconds;
        };
        PropertyChanged += (_, e) =>
        {
            // The view's XAML assigns ContextMenu on this facade; CellGrid owns the right-click
            // target, so mirror the menu onto it and keep CellGrid's built-in menu out of the way.
            if (e.Property == ContextMenuProperty)
            {
                _cellGrid.ContextMenu = ContextMenu;
            }
        };
        Content = _cellGrid;
    }

    public event EventHandler? SelectionChanged;

    public event EventHandler<ResultGridCellEventArgs>? CellDoubleTapped;

    public event EventHandler<string>? ColumnHeaderDoubleTapped;

    public event EventHandler<string>? StatusChanged;

    public event EventHandler? FilterChanged;

    public event EventHandler? GroupingChanged;

    public TableOfSqlResults? Table => _table;

    public IReadOnlyList<ResultGridColumn> Columns => _columns;

    public IReadOnlyList<int> ColumnOrder => _cellGrid.ColumnOrder;

    public IReadOnlyList<int> GroupColumns => _cellGrid.GroupColumns;

    public IReadOnlyList<string> GroupColumnHeaders =>
        [.. _cellGrid.GroupColumns
            .Where(static column => column >= 0)
            .Select(GetColumnHeader)];

    public TableRow? GetRowAt(int index)
    {
        if (index < 0 || index >= _cellGrid.ViewRows.Count)
        {
            return null;
        }

        GridRow shown = _cellGrid.ViewRows[index];
        return shown.IsGroup || shown.SourceIndex < 0 || shown.SourceIndex >= _baseRows.Count
            ? null
            : _baseRows[shown.SourceIndex];
    }

    public bool IsGrouped => _cellGrid.GroupColumns.Count > 0;

    public int SortColumnIndex => _cellGrid.SortColumn;

    public bool SortDescending => _cellGrid.SortDescending;

    public string SearchText => _cellGrid.SearchText;

    public int VisibleRowCount => _cellGrid.FilteredCount;

    public int RenderedRowCount => _cellGrid.ViewRows.Count;

    public int ActiveFilterCount => _cellGrid.ColumnFilters.Count;

    public int ActiveAggregateCount => _cellGrid.Aggregates.Values.Sum(static values => values.Count);

    public string GroupModeText => _cellGrid.GroupColumns.Count == 0
        ? "None"
        : string.Join(" > ", _cellGrid.GroupColumns.Select(static index => index.ToString(CultureInfo.InvariantCulture)));

    public string LastAction => _lastAction;

    public int LastBuildMs => _lastBuildMs;

    /// <summary>True while a header drag shows its ghost label.</summary>
    public bool IsDragGhostVisible => _cellGrid.IsDragGhostVisible;

    public string DragGhostText => _cellGrid.DragGhostText;

    public Rect DragGhostRect => _cellGrid.DragGhostRect;

    /// <summary>The ghost is drawn inside the grid and moved on every pointer move.</summary>
    public bool DragGhostUsesAnchoredPlacement => true;

    public ContextMenu? GridContextMenu
    {
        get => _cellGrid.ContextMenu;
        set => _cellGrid.ContextMenu = value;
    }

    public void SetTable(TableOfSqlResults? table, bool preserveScroll = false)
    {
        double offset = preserveScroll ? GetVerticalOffset() : 0;
        _table = table;
        _columns.Clear();
        _findMatches.Clear();
        _findIndex = -1;
        if (table is not null)
        {
            for (int index = 0; index < table.Headers.Count; index++)
            {
                _columns.Add(new ResultGridColumn(table, index));
            }
        }

        _baseRows = ResolveBaseRows();
        ResultTableData? data = BuildTableData();
        if (data is null)
        {
            _cellGrid.Table = null;
        }
        else
        {
            _cellGrid.Table = data;
        }

        _lastBuildMs = (int)_cellGrid.LastBuildMilliseconds;
        _lastAction = $"{VisibleRowCount:N0} rows";
        StatusChanged?.Invoke(this, _lastAction);
        if (offset > 0)
        {
            Dispatcher.UIThread.Post(() => SetVerticalOffset(offset), DispatcherPriority.Loaded);
        }
    }

    /// <summary>Re-renders the current table without dropping filters, grouping or sorting.</summary>
    public void RefreshData(bool preserveScroll = true)
    {
        if (_suspendRefresh)
        {
            return;
        }

        double offset = preserveScroll ? GetVerticalOffset() : 0;
        _baseRows = ResolveBaseRows();
        ResultTableData? data = BuildTableData();
        if (data is null)
        {
            _cellGrid.Table = null;
        }
        else
        {
            _cellGrid.UpdateTable(data);
        }

        _lastBuildMs = (int)_cellGrid.LastBuildMilliseconds;
        _lastAction = $"{VisibleRowCount:N0} rows";
        StatusChanged?.Invoke(this, _lastAction);
        if (offset > 0)
        {
            Dispatcher.UIThread.Post(() => SetVerticalOffset(offset), DispatcherPriority.Loaded);
        }
    }

    public void SuspendUpdates() => _suspendRefresh = true;

    public void ResumeUpdates(bool refresh = true)
    {
        _suspendRefresh = false;
        if (refresh)
        {
            RefreshData(preserveScroll: true);
        }
    }

    public void ApplySearch(string? text, bool contains = true)
    {
        _cellGrid.ContainsSearch = contains;
        string next = text?.Trim() ?? string.Empty;
        if (_cellGrid.SearchText != next)
        {
            _cellGrid.SearchText = next;
        }

        _lastAction = $"{VisibleRowCount:N0} rows";
        StatusChanged?.Invoke(this, _lastAction);
    }

    public void SetGroupColumns(IEnumerable<int> columns) => _cellGrid.SetGroupColumns(columns);

    public void ToggleGroup(int columnIndex) => _cellGrid.ToggleGrouping(columnIndex);

    public void ClearGrouping() => _cellGrid.SetGroupColumns([]);

    public void SortBy(int columnIndex, bool descending) => _cellGrid.SortBy(columnIndex, descending);

    public void ExpandAll() => _cellGrid.ExpandAllGroups();

    public void CollapseAll() => _cellGrid.CollapseAllGroups();

    public void ClearAllFilters() => _cellGrid.ClearFilters();

    public bool IsPinned(int columnIndex) => _cellGrid.FrozenColumns.Contains(columnIndex);

    public IReadOnlyList<int> PinnedColumns => _cellGrid.FrozenColumns;

    public void TogglePin(int columnIndex) => _cellGrid.ToggleFrozen(columnIndex);

    public bool IsColumnVisible(int columnIndex) => _cellGrid.IsColumnVisible(columnIndex);

    public void SetColumnVisible(int columnIndex, bool visible) => _cellGrid.SetColumnVisible(columnIndex, visible);

    public void SetAllColumnsVisible(bool visible) => _cellGrid.SetAllColumnsVisible(visible);

    public void MoveColumn(int from, int to) => MoveColumnTo(from, to);

    public void MoveColumnTo(int fromColumn, int toColumn)
    {
        int position = _cellGrid.DisplayPositionOf(toColumn);
        if (position < 0)
        {
            position = Math.Max(0, _cellGrid.ColumnOrder.Count - 1);
        }

        _cellGrid.MoveColumn(fromColumn, position);
    }

    public void ScrollToColumn(string header)
    {
        int column = _columns.ToList().FindIndex(candidate =>
            string.Equals(candidate.Header, header, StringComparison.Ordinal));
        if (column >= 0)
        {
            _cellGrid.ScrollToColumn(column);
        }
    }

    public void ClearSelection() => _cellGrid.ClearSelection();

    public IReadOnlyList<TableCellSelection> GetSelectedCells()
    {
        if (!_cellGrid.HasSelection)
        {
            return [];
        }

        (int top, int left, int bottom, int right) = _cellGrid.Chosen;
        var selected = new List<TableCellSelection>();
        for (int row = top; row <= bottom; row++)
        {
            if (GetRowAt(row) is null)
            {
                continue;
            }

            for (int position = left; position <= right; position++)
            {
                int column = _cellGrid.TableColumnAt(position);
                if (column >= 0)
                {
                    selected.Add(new TableCellSelection(row, column, BuildCellText(row, column)));
                }
            }
        }

        return selected;
    }

    public IReadOnlyList<TableRow> GetSelectedRows()
    {
        if (!_cellGrid.HasSelection)
        {
            return [];
        }

        (int top, _, int bottom, _) = _cellGrid.Chosen;
        var rows = new List<TableRow>();
        var seen = new HashSet<TableRow>(ReferenceEqualityComparer.Instance);
        for (int row = top; row <= bottom; row++)
        {
            if (GetRowAt(row) is { } tableRow && seen.Add(tableRow))
            {
                rows.Add(tableRow);
            }
        }

        return rows;
    }

    public TableRow? CurrentRow => GetRowAt(_cellGrid.Caret.Row);

    public int CurrentRowIndex => _cellGrid.Caret.Row;

    public int CurrentColumnIndex => _cellGrid.TableColumnAt(_cellGrid.Caret.Column);

    /// <summary>Cell the context menu was opened on (-1 when it was opened on a header).</summary>
    public int ContextRowIndex => _cellGrid.Caret.Row;

    /// <summary>Column the context menu was opened on (-1 when it was opened on a header).</summary>
    public int ContextColumnIndex => _cellGrid.TableColumnAt(_cellGrid.Caret.Column);

    public string BuildSelectionText(bool includeHeaders = false)
    {
        if (!_cellGrid.HasSelection || _cellGrid.ViewRows.Count == 0 || _cellGrid.ColumnOrder.Count == 0)
        {
            return string.Empty;
        }

        (int top, int left, int bottom, int right) = _cellGrid.Chosen;
        var builder = new StringBuilder();
        if (includeHeaders)
        {
            for (int position = left; position <= right; position++)
            {
                if (position > left)
                {
                    builder.Append('\t');
                }

                builder.Append(GetColumnHeader(_cellGrid.TableColumnAt(position)));
            }

            builder.AppendLine();
        }

        bool firstRow = true;
        for (int row = top; row <= bottom; row++)
        {
            if (GetRowAt(row) is null)
            {
                continue;
            }

            if (!firstRow)
            {
                builder.AppendLine();
            }

            firstRow = false;
            for (int position = left; position <= right; position++)
            {
                if (position > left)
                {
                    builder.Append('\t');
                }

                builder.Append(BuildCellText(row, _cellGrid.TableColumnAt(position)));
            }
        }

        return builder.ToString();
    }

    public string BuildCurrentRowText()
    {
        int row = _cellGrid.Caret.Row;
        if (GetRowAt(row) is null)
        {
            return string.Empty;
        }

        return string.Join('\t', _columns.Select(column => BuildCellText(row, column.Index)));
    }

    public string BuildCellText(int row, int column)
    {
        TableRow? tableRow = GetRowAt(row);
        if (tableRow is null || column < 0 || column >= _columns.Count || column >= tableRow.Fields.Length)
        {
            return string.Empty;
        }

        object? value = tableRow.Fields[column];
        return ResultGridColumn.IsNull(value) ? string.Empty : _columns[column].Format(value);
    }

    public string BuildRowText(int row, ResultGridRowCopyFormat format)
    {
        TableRow? tableRow = GetRowAt(row);
        if (tableRow is null || _columns.Count == 0)
        {
            return string.Empty;
        }

        List<int> columns = [.. _cellGrid.ColumnOrder.Where(column => _cellGrid.IsColumnVisible(column))];
        if (columns.Count == 0)
        {
            columns = [.. Enumerable.Range(0, _columns.Count)];
        }

        string[] headers = [.. columns.Select(GetColumnHeader)];
        string[] values = [.. columns.Select(column => BuildCellText(row, column))];

        return format switch
        {
            ResultGridRowCopyFormat.Tsv => string.Join('\t', values),
            ResultGridRowCopyFormat.Markdown => BuildMarkdown(headers, values),
            ResultGridRowCopyFormat.Json => BuildJsonRow(tableRow, columns, headers),
            ResultGridRowCopyFormat.SqlInsert => BuildSqlInsert(tableRow, columns, headers),
            _ => string.Empty,
        };
    }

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

    public int Find(string? query, bool forward = true)
    {
        string text = query?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            ClearFind();
            return 0;
        }

        _findMatches.Clear();
        if (GroupColumns.Count > 0)
        {
            ExpandAll();
        }

        for (int row = 0; row < _cellGrid.ViewRows.Count; row++)
        {
            if (_cellGrid.ViewRows[row].IsGroup)
            {
                continue;
            }

            for (int column = 0; column < _columns.Count; column++)
            {
                if (BuildCellText(row, column).Contains(text, StringComparison.OrdinalIgnoreCase))
                {
                    _findMatches.Add((row, column));
                }
            }
        }

        if (_findMatches.Count == 0)
        {
            _findIndex = -1;
            _cellGrid.ClearMatches();
            return 0;
        }

        _findIndex = forward
            ? (_findIndex + 1 + _findMatches.Count) % _findMatches.Count
            : (_findIndex - 1 + _findMatches.Count) % _findMatches.Count;
        (int matchRow, int matchColumn) = _findMatches[_findIndex];
        var spots = new List<(int Row, int Column)>(_findMatches.Count);
        foreach ((int row, int column) in _findMatches)
        {
            int position = _cellGrid.DisplayPositionOf(column);
            if (position >= 0)
            {
                spots.Add((row, position));
            }
        }

        _cellGrid.SetMatches(spots, _findIndex);
        int caret = _cellGrid.DisplayPositionOf(matchColumn);
        if (caret >= 0)
        {
            _cellGrid.Choose((matchRow, caret), (matchRow, caret));
            _cellGrid.ScrollToColumn(matchColumn);
        }

        return _findMatches.Count;
    }

    public void ClearFind()
    {
        _findMatches.Clear();
        _findIndex = -1;
        _cellGrid.ClearMatches();
    }

    public int CurrentFindIndex => _findIndex;

    public int FindMatchCount => _findMatches.Count;

    public void FilterByValue(int columnIndex, string value)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        _cellGrid.SetColumnFilter(columnIndex, [value]);
        _lastAction = $"filter {_columns[columnIndex].Header}: {value}";
        StatusChanged?.Invoke(this, _lastAction);
    }

    public void ClearColumnFilterFor(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        _cellGrid.SetColumnFilter(columnIndex, null);
        _lastAction = $"cleared filter {_columns[columnIndex].Header}";
        StatusChanged?.Invoke(this, _lastAction);
    }

    public void SetAggregate(int columnIndex, ColumnSummaryType aggregate, bool enabled)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        ColumnAggregate mapped = aggregate switch
        {
            ColumnSummaryType.Sum => ColumnAggregate.Sum,
            ColumnSummaryType.Count => ColumnAggregate.Count,
            ColumnSummaryType.Average => ColumnAggregate.Average,
            ColumnSummaryType.Min => ColumnAggregate.Min,
            ColumnSummaryType.Max => ColumnAggregate.Max,
            ColumnSummaryType.Distinct => ColumnAggregate.Distinct,
            _ => ColumnAggregate.None,
        };
        _cellGrid.SetAggregate(columnIndex, mapped, enabled);
        _lastAction = enabled
            ? $"aggregate {_columns[columnIndex].Header}: {aggregate}"
            : $"aggregate {_columns[columnIndex].Header}: cleared";
        StatusChanged?.Invoke(this, _lastAction);
    }

    public IReadOnlyList<string> SummaryLines(int columnIndex) => _cellGrid.SummaryLines(columnIndex);

    public double GetVerticalOffset() => _cellGrid.ScrollOffset.Y;

    public void SetVerticalOffset(double offset) =>
        _cellGrid.ScrollTo(new Vector(_cellGrid.ScrollOffset.X, offset));

    public string BuildStatusText()
    {
        return $"{VisibleRowCount:N0} rows \u00b7 {GroupColumns.Count} group level(s) \u00b7 " +
            $"{RenderedRowCount:N0} rendered \u00b7 0 realized \u00b7 {_lastBuildMs} ms \u00b7 {_lastAction}";
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _cellGrid.Focus();
    }

    private IReadOnlyList<TableRow> ResolveBaseRows()
    {
        if (_table is null)
        {
            return [];
        }

        return _table.Rows.Count > 0 ? _table.Rows : [.. _table.FilteredRows];
    }

    private ResultTableData? BuildTableData()
    {
        if (_table is null || _columns.Count == 0)
        {
            return null;
        }

        var rows = new List<object?[]>(_baseRows.Count);
        foreach (TableRow row in _baseRows)
        {
            rows.Add(row.Fields);
        }

        var headers = new string[_columns.Count];
        var typeCodes = new TypeCode[_columns.Count];
        var typeNames = new string?[_columns.Count];
        var scales = new int?[_columns.Count];
        for (int index = 0; index < _columns.Count; index++)
        {
            headers[index] = _columns[index].Header;
            typeCodes[index] = _columns[index].TypeCode;
            typeNames[index] = _columns[index].TypeName;
            scales[index] = _columns[index].TypeCode == TypeCode.Decimal
                ? _table.GetNumericScale(index)
                : null;
        }

        return ResultTableData.Create(headers, typeCodes, rows, typeNames, scales);
    }

    private string GetColumnHeader(int columnIndex) =>
        columnIndex >= 0 && columnIndex < _columns.Count ? _columns[columnIndex].Header : string.Empty;

    private void OnCellDoubleTapped(object? sender, CellDoubleTappedEventArgs e)
    {
        if (e.SourceIndex < 0 || e.SourceIndex >= _baseRows.Count ||
            e.Column < 0 || e.Column >= _columns.Count)
        {
            return;
        }

        TableRow row = _baseRows[e.SourceIndex];
        CellDoubleTapped?.Invoke(this, new ResultGridCellEventArgs(row, e.Column, BuildCellText(e.Row, e.Column)));
    }

    private static string BuildMarkdown(string[] headers, string[] values)
    {
        var text = new StringBuilder();
        text.Append("| ").Append(string.Join(" | ", headers.Select(EscapeMarkdown))).Append(" |\n");
        text.Append("| ").Append(string.Join(" | ", headers.Select(static _ => "---"))).Append(" |\n");
        text.Append("| ").Append(string.Join(" | ", values.Select(EscapeMarkdown))).Append(" |");
        return text.ToString();
    }

    private static string BuildJsonRow(TableRow row, List<int> columns, string[] headers)
    {
        var text = new StringBuilder();
        text.Append("{\n");
        for (int index = 0; index < columns.Count; index++)
        {
            text.Append("  ").Append(JsonString(headers[index])).Append(": ")
                .Append(JsonValue(row.Fields[columns[index]]));
            text.Append(index < columns.Count - 1 ? "," : string.Empty).Append('\n');
        }

        text.Append('}');
        return text.ToString();
    }

    private static string BuildSqlInsert(TableRow row, List<int> columns, string[] headers)
    {
        string names = string.Join(", ", headers.Select(header => $"\"{header.Replace("\"", "\"\"")}\""));
        string literals = string.Join(", ", columns.Select(column => SqlLiteral(row.Fields[column])));
        return $"INSERT INTO <table> ({names}) VALUES ({literals});";
    }

    private static string EscapeMarkdown(string value) =>
        value.Replace("|", "\\|").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');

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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _columns.Clear();
        _baseRows = [];
        _table = null;
    }
}

public sealed class ResultGridCellEventArgs(TableRow row, int columnIndex, string text) : EventArgs
{
    public TableRow Row { get; } = row;

    public int ColumnIndex { get; } = columnIndex;

    public string Text { get; } = text;
}

public readonly record struct TableCellSelection(int Row, int Column, string Text);
