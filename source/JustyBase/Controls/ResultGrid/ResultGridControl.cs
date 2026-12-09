using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Presentation;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Models;
using JustyBase.Services.ResultGrid;
using TreeDataGridCore;
using TreeDataGridCore.Models;
using CoreGridLength = TreeDataGridCore.GridLength;
using AvaloniaGridLength = Avalonia.Controls.GridLength;
using TreeDataGridCore.Selection;
using AvaloniaGrid = Avalonia.Controls.Grid;

namespace JustyBase.Controls.ResultGrid;

/// <summary>
/// Result grid renderer built on TreeDataGrid. It owns sorting, grouping, distinct-value
/// filters and pinned aggregates; data loading, export, spill and row-detail state stay in
/// the view model.
/// </summary>
public sealed partial class ResultGridControl : UserControl, IDisposable
{
    private const string GroupExpanderName = "GroupExpander";
    private const string FilterButtonName = "FilterButton";
    private const string PinButtonName = "PinButton";
    private const string GroupButtonName = "GroupButton";
    private const double SummaryMinHeight = 27;
    private const double SummaryLineHeight = 16;
    private const int FilterValueLimit = 10_000;

    private readonly List<int> _columnOrder = [];
    private readonly List<int> _groupColumns = [];
    private readonly Dictionary<int, HashSet<object?>> _columnFilters = [];
    private readonly Dictionary<int, HashSet<ColumnSummaryType>> _aggregates = [];
    private readonly VirtualResultRows _rows = new();
    private readonly List<TableRow> _visibleRows = [];
    private readonly List<ResultGridColumn> _columns = [];
    private readonly List<Border> _frozenSummaryCells = [];
    private readonly List<Border> _dataSummaryCells = [];
    private readonly List<int> _pinnedColumns = [];
    private readonly HashSet<int> _autoPinnedByGrouping = [];
    private readonly HashSet<int> _hiddenColumns = [];
    private List<int> _dataColumns = [];

    private AvaloniaGrid? _layout;
    private TreeDataGrid? _frozenGrid;
    private TreeDataGrid? _dataGrid;
    private TreeDataGridCore.FlatTreeDataGridSource<ResultGridRow>? _frozenSource;
    private TreeDataGridCore.FlatTreeDataGridSource<ResultGridRow>? _dataSource;
    private ScrollViewer? _frozenScroll;
    private ScrollViewer? _dataScroll;
    private ScrollViewer? _dataSummaryScroll;
    private Border? _frozenSummaryHost;
    private Border? _dataSummaryHost;
    private StackPanel? _frozenSummaryPanel;
    private Panel? _root;
    private Panel? _overlay;
    private Popup? _dragPopup;
    private TextBlock? _dragGhostText;
    private bool _syncingScroll;

    private TableOfSqlResults? _table;
    private ResultGridVirtualGrouping? _grouping;
    private string _search = string.Empty;
    private bool _containsSearch = true;
    private int _sortColumn = -1;
    private bool _descending;
    private string _lastAction = string.Empty;
    private int _lastBuildMs;
    private double _summaryHeight;
    private double _appliedFrozenWidth = -1;
    private bool _disposed;
    private bool _suspendRefresh;

    public ResultGridControl()
    {
        Focusable = true;
        CreateLayout();
    }

    public event EventHandler? SelectionChanged;

    public event EventHandler<ResultGridCellEventArgs>? CellDoubleTapped;

    /// <summary>Raised when a column header is double-clicked; carries the header text as declared.</summary>
    public event EventHandler<string>? ColumnHeaderDoubleTapped;

    public event EventHandler<string>? StatusChanged;

    public event EventHandler? FilterChanged;

    public event EventHandler? GroupingChanged;

    /// <summary>Raised when a header grip drag starts, so hosts can reveal a drop target.</summary>
    public event EventHandler? HeaderDragStarted;

    /// <summary>Raised while a header grip drag moves; the position is relative to this control.</summary>
    public event EventHandler<ResultGridHeaderDragEventArgs>? HeaderDragMoved;

    /// <summary>Raised when a header grip drag finishes.</summary>
    public event EventHandler? HeaderDragEnded;

    /// <summary>Raised when a header drag ends; the position is relative to this control.</summary>
    public event EventHandler<ResultGridColumnDroppedEventArgs>? ColumnHeaderDropped;

    public TableOfSqlResults? Table => _table;

    public IReadOnlyList<ResultGridColumn> Columns => _columns;

    public IReadOnlyList<int> ColumnOrder => _columnOrder;

    public IReadOnlyList<int> GroupColumns => _groupColumns;

    public IReadOnlyList<string> GroupColumnHeaders =>
        _groupColumns.Select(index => index >= 0 && index < _columns.Count ? _columns[index].Header : string.Empty).ToList();

    public TableRow? GetRowAt(int index) =>
        index >= 0 && index < _rows.Count ? _rows[index].Row : null;

    public bool IsGrouped => _groupColumns.Count > 0;

    public int SortColumnIndex => _sortColumn;

    public bool SortDescending => _descending;

    public string SearchText => _search;

    public int VisibleRowCount => _visibleRows.Count;

    public int RenderedRowCount => _rows.Count;

    /// <summary>Rows the virtual list has materialized since the last layout change.</summary>
    internal int MaterializedRowCount => _rows.MaterializedCount;

    public int ActiveFilterCount => _columnFilters.Count;

    public int ActiveAggregateCount => _aggregates.Values.Sum(static values => values.Count);

    public string GroupModeText => _groupColumns.Count == 0
        ? "None"
        : string.Join(" > ", _groupColumns.Select(static index => index.ToString(CultureInfo.InvariantCulture)));

    public string LastAction => _lastAction;

    public int LastBuildMs => _lastBuildMs;

    public ContextMenu? GridContextMenu
    {
        get => _dataGrid?.ContextMenu;
        set
        {
            if (_dataGrid is not null)
            {
                _dataGrid.ContextMenu = value;
            }

            if (_frozenGrid is not null)
            {
                _frozenGrid.ContextMenu = value;
            }
        }
    }

    // ------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------

    private void CreateLayout()
    {
        _layout = new AvaloniaGrid
        {
            ColumnDefinitions = new ColumnDefinitions("0,*"),
            // Keep row 1 present at all times (zero height until an aggregate is selected):
            // switching between one and two RowDefinitions leaves Grid.Row=1 arranged in
            // row 0, which makes the summary strip cover the whole grid.
            RowDefinitions = new RowDefinitions("*,0"),
        };

        _frozenGrid = CreateInnerGrid();
        _dataGrid = CreateInnerGrid();
        AvaloniaGrid.SetColumn(_frozenGrid, 0);
        AvaloniaGrid.SetRow(_frozenGrid, 0);
        AvaloniaGrid.SetColumn(_dataGrid, 1);
        AvaloniaGrid.SetRow(_dataGrid, 0);
        _layout.Children.Add(_frozenGrid);
        _layout.Children.Add(_dataGrid);

        _frozenSummaryPanel = new StackPanel { Orientation = Orientation.Horizontal };
        _frozenSummaryHost = new Border
        {
            Classes = { "summaryStrip" },
            Child = _frozenSummaryPanel,
        };
        AvaloniaGrid.SetColumn(_frozenSummaryHost, 0);
        AvaloniaGrid.SetRow(_frozenSummaryHost, 1);
        _layout.Children.Add(_frozenSummaryHost);

        _dataSummaryScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Orientation = Orientation.Horizontal },
        };
        _dataSummaryScroll.Classes.Add("summaryScroll");
        _dataSummaryHost = new Border
        {
            Classes = { "summaryStrip" },
            Child = _dataSummaryScroll,
            IsVisible = false,
        };
        AvaloniaGrid.SetColumn(_dataSummaryHost, 1);
        AvaloniaGrid.SetRow(_dataSummaryHost, 1);
        _layout.Children.Add(_dataSummaryHost);

        _overlay = new Panel
        {
            IsHitTestVisible = false,
        };
        _dragGhostText = new TextBlock { Classes = { "dragGhostText" } };
        // A popup lives in a separate top-level layer, so the dragged header label stays
        // visible above the GROUP BY panel (both UserControls clip their own bounds).
        // AnchorAndGravity plus a moving PlacementRect makes it track the cursor; Avalonia's
        // PlacementMode.Pointer freezes at the opening position and cannot be used here.
        _dragPopup = new Popup
        {
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupAnchor.TopLeft,
            PlacementGravity = PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.None,
            HorizontalOffset = 6,
            VerticalOffset = 6,
            IsLightDismissEnabled = false,
            IsHitTestVisible = false,
            Child = new Border
            {
                Classes = { "dragGhost" },
                IsHitTestVisible = false,
                Child = _dragGhostText,
            },
        };
        _overlay.Children.Add(_dragPopup);

        _root = new Panel();
        _root.Children.Add(_layout);
        _root.Children.Add(_overlay);
        Content = _root;
    }

    private TreeDataGrid CreateInnerGrid()
    {
        var grid = new TreeDataGrid
        {
            CanUserSortColumns = false,
            CanUserResizeColumns = true,
            SelectionMode = TreeDataGridSelectionMode.Cell | TreeDataGridSelectionMode.Multiple,
        };

        grid.AddHandler(PointerPressedEvent, OnCellPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.AddHandler(PointerMovedEvent, OnCellPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.AddHandler(PointerReleasedEvent, OnCellPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.AddHandler(PointerCaptureLostEvent, OnCellPointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.AddHandler(KeyDownEvent, OnCellKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.DoubleTapped += OnCellDoubleTapped;
        grid.RowPrepared += OnRowPrepared;
        grid.RowClearing += OnRowClearing;
        grid.LayoutUpdated += OnGridLayoutUpdated;
        return grid;
    }

    private TreeDataGridPresentationOptions<ResultGridRow> CreatePresentationOptions(
        IReadOnlyList<int> columns)
    {
        var options = new TreeDataGridPresentationOptions<ResultGridRow>();

        foreach (int index in columns)
        {
            int columnIndex = index;
            options.Columns[ColumnKey(columnIndex)] = column =>
                new Avalonia.Controls.Models.TreeDataGrid.TemplateColumn<ResultGridRow>(
                    column.Header,
                    new FuncDataTemplate<ResultGridRow>((row, _) => BuildDataCell(row, columnIndex)),
                    width: new AvaloniaGridLength(ColumnWidth(columnIndex)));
        }

        return options;
    }

    private static string ColumnKey(int index) => $"col{index}";

    private double ColumnWidth(int index)
    {
        if (index < 0 || index >= _columns.Count)
        {
            return 180;
        }

        // The frozen group column must fit a label like "NAME = VALUE (count)"; otherwise
        // the group header is visible but unreadably truncated.
        return index == GroupLabelColumn
            ? Math.Max(_columns[index].Width, 280)
            : _columns[index].Width;
    }

    /// <summary>
    /// Column that draws a group header: the outermost grouping column, which grouping freezes
    /// at the left edge. Falls back to the first scrollable column when it is not pinned.
    /// </summary>
    private int GroupLabelColumn
    {
        get
        {
            if (_groupColumns.Count == 0)
            {
                return -1;
            }

            int grouped = _groupColumns[0];
            if (_pinnedColumns.Contains(grouped))
            {
                return grouped;
            }

            return _pinnedColumns.Count > 0 ? _pinnedColumns[0] : _dataColumns.Count > 0 ? _dataColumns[0] : -1;
        }
    }

    private DockPanel BuildLabelCell(ResultGridRow row)
    {
        var text = new TextBlock
        {
            Text = row.GroupLabel,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (this.TryFindResource("ResultGroupForegroundBrush", ActualThemeVariant, out object? groupForeground) &&
            groupForeground is IBrush groupBrush)
        {
            text.Foreground = groupBrush;
        }

        var expander = new ToggleButton
        {
            Name = GroupExpanderName,
            Classes = { "group-expander" },
            Tag = row.GroupPath,
            IsChecked = row.IsExpanded,
            Content = row.Glyph,
            Focusable = true,
        };
        AutomationProperties.SetName(
            expander,
            $"{(row.IsExpanded ? "Collapse" : "Expand")} group {row.GroupLabel}");
        expander.Click += (_, _) => ToggleGroupPath(row.GroupPath);
        // A single click only selects the cell; double-clicking the group name expands or
        // collapses it, the same as the expander triangle. PointerReleased cannot be used
        // here: a double click raises it twice and would toggle the group back and forth.
        text.DoubleTapped += (_, e) =>
        {
            ToggleGroupPath(row.GroupPath);
            e.Handled = true;
        };

        var panel = new DockPanel
        {
            // Every level is indented from the grid's left edge; the label never sits in the
            // grouped column, so a scrolled column cannot drag the group header out of view.
            Margin = new Thickness(4 + (12 * Math.Max(0, row.Level)), 0, 4, 0),
        };
        ToolTip.SetTip(panel, row.GroupLabel);
        DockPanel.SetDock(expander, Avalonia.Controls.Dock.Left);
        panel.Children.Add(expander);
        panel.Children.Add(text);
        return panel;
    }

    private void ToggleGroupPath(string path)
    {
        if (_grouping is null || path.Length == 0)
        {
            return;
        }

        ApplyGroupingLayoutChange(() => _grouping.Toggle(path));
    }

    /// <summary>
    /// Expand/collapse only changes which rows of the cached group layout are visible. Reusing the
    /// index, the sort order and the TreeDataGrid sources keeps one click at O(groups) instead of
    /// re-filtering, re-sorting and re-materializing the whole result.
    /// </summary>
    private void ApplyGroupingLayoutChange(Action change)
    {
        if (_grouping is null)
        {
            return;
        }

        double offset = GetVerticalOffset();
        change();
        _rows.SetProvider(MaterializeGroupedRow, _grouping.TotalRows);
        _lastAction = $"group {_grouping.TotalRows:N0} rows";
        StatusChanged?.Invoke(this, _lastAction);

        if (offset > 0)
        {
            Dispatcher.UIThread.Post(() => SetVerticalOffset(offset), DispatcherPriority.Loaded);
        }
    }

    private ResultGridRow MaterializeGroupedRow(int index) =>
        _grouping?.GetAt(index) switch
        {
            VirtualGroupHeaderRow header => ResultGridRow.Header(header, index),
            TableRow row => ResultGridRow.Data(row, index),
            _ => ResultGridRow.Placeholder,
        };

    private Control BuildDataCell(ResultGridRow? row, int columnIndex)
    {
        if (row is null)
        {
            return new TextBlock();
        }

        if (row.IsGroup)
        {
            // The group header is anchored at the grid's left edge (first scrollable column)
            // instead of the grouping column's position; other columns show their aggregate
            // text (if any) for the group.
            return columnIndex == GroupLabelColumn
                ? BuildLabelCell(row)
                : CreateCellText(
                    row.AggregateText(columnIndex),
                    "aggregate",
                    right: columnIndex >= 0 && columnIndex < _columns.Count && _columns[columnIndex].IsNumeric);
        }

        if (row.Row is null)
        {
            return new TextBlock();
        }

        return columnIndex >= 0 && columnIndex < _columns.Count
            ? _columns[columnIndex].BuildCell(row.Row.Fields[columnIndex])
            : new TextBlock();
    }

    private static TextBlock CreateCellText(string text, string className, bool right = false)
    {
        var block = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
            HorizontalAlignment = right ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
        };
        block.Classes.Add("resultCell");
        block.Classes.Add(className);
        return block;
    }

    private void OnRowPrepared(object? sender, TreeDataGridRowEventArgs e) => ApplyRowBackground(e.Row);

    private void OnRowClearing(object? sender, TreeDataGridRowEventArgs e) => e.Row.Background = null;

    private void ApplyRowBackground(TreeDataGridRow row)
    {
        if (row.RowIndex >= 0 && row.RowIndex < _rows.Count && _rows[row.RowIndex].IsGroup)
        {
            var level = _rows[row.RowIndex].Level;
            string key = level <= 0 ? "ResultGroupLevel0Brush"
                : level == 1 ? "ResultGroupLevel1Brush"
                : "ResultGroupLevel2Brush";
            if (this.TryFindResource(key, ActualThemeVariant, out object? groupValue) && groupValue is IBrush groupBrush)
            {
                row.Background = groupBrush;
            }

            return;
        }

        string backgroundKey = row.RowIndex % 2 == 0
            ? "ResultGridBackgroundBrush"
            : "ResultGridRowAltBrush";
        if (this.TryFindResource(backgroundKey, ActualThemeVariant, out object? value) && value is IBrush brush)
        {
            row.Background = brush;
        }
    }

    private void RefreshRowBackgrounds()
    {
        foreach (TreeDataGrid? grid in new[] { _frozenGrid, _dataGrid })
        {
            if (grid is null)
            {
                continue;
            }

            foreach (TreeDataGridRow row in grid.GetVisualDescendants().OfType<TreeDataGridRow>())
            {
                ApplyRowBackground(row);
            }
        }
    }

    // ------------------------------------------------------------------
    // Data and state
    // ------------------------------------------------------------------

    public void SetTable(TableOfSqlResults? table, bool preserveScroll = false)
    {
        double offset = preserveScroll ? GetVerticalOffset() : 0;
        _table = table;
        _columns.Clear();
        _columnOrder.Clear();
        _columnFilters.Clear();
        _aggregates.Clear();
        _groupColumns.Clear();
        _pinnedColumns.Clear();
        _autoPinnedByGrouping.Clear();
        _hiddenColumns.Clear();
        _dataColumns.Clear();
        _grouping = null;
        _sortColumn = -1;
        _descending = false;
        _search = string.Empty;

        if (table is not null)
        {
            for (int i = 0; i < table.Headers.Count; i++)
            {
                _columns.Add(new ResultGridColumn(table, i));
                _columnOrder.Add(i);
            }
        }

        RebuildModels(restoreOffset: offset);
    }

    public void ApplySearch(string? text, bool contains = true)
    {
        string next = text?.Trim() ?? string.Empty;
        if (string.Equals(_search, next, StringComparison.Ordinal) && _containsSearch == contains)
        {
            return;
        }

        _search = next;
        _containsSearch = contains;
        RebuildModels(preserveScroll: true);
    }

    /// <summary>Re-renders the current table without dropping filters, grouping or sorting.</summary>
    public void RefreshData(bool preserveScroll = true)
    {
        if (!_suspendRefresh)
        {
            RebuildModels(preserveScroll: preserveScroll);
        }
    }

    /// <summary>Stops layout work while the view model replaces the row collection.</summary>
    public void SuspendUpdates() => _suspendRefresh = true;

    /// <summary>Resumes layout work and rebuilds once, after a bulk row replacement.</summary>
    public void ResumeUpdates(bool refresh = true)
    {
        _suspendRefresh = false;
        if (refresh)
        {
            RebuildModels(preserveScroll: true);
        }
    }

    public void SetGroupColumns(IEnumerable<int> columns)
    {
        int[] requested = [.. columns];
        _groupColumns.Clear();
        foreach (int column in requested)
        {
            if (column >= 0 && column < _columns.Count && !_groupColumns.Contains(column))
            {
                _groupColumns.Add(column);
            }
        }

        NormalizeGroupingFreeze();
        RebuildModels(preserveScroll: true);
        GroupingChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleGroup(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        if (!_groupColumns.Remove(columnIndex))
        {
            _groupColumns.Add(columnIndex);
        }

        SetGroupColumns(_groupColumns);
    }

    /// <summary>
    /// Keeps the outermost grouping column frozen and leftmost so its group header cannot
    /// scroll out of view horizontally. Columns automatically frozen for grouping are released
    /// again when grouping ends; pins the user made themselves are never removed.
    /// </summary>
    private void NormalizeGroupingFreeze()
    {
        foreach (int column in _autoPinnedByGrouping.ToArray())
        {
            if (_groupColumns.Count > 0 && column == _groupColumns[0])
            {
                continue;
            }

            _autoPinnedByGrouping.Remove(column);
            _pinnedColumns.Remove(column);
            _columnOrder.Remove(column);
            _columnOrder.Insert(Math.Min(_pinnedColumns.Count, _columnOrder.Count), column);
        }

        if (_groupColumns.Count == 0)
        {
            return;
        }

        int target = _groupColumns[0];
        if (!_pinnedColumns.Contains(target))
        {
            _autoPinnedByGrouping.Add(target);
            _pinnedColumns.Insert(0, target);
        }
        else if (_pinnedColumns[0] != target)
        {
            _pinnedColumns.Remove(target);
            _pinnedColumns.Insert(0, target);
        }
        else
        {
            return;
        }

        _columnOrder.Remove(target);
        _columnOrder.Insert(0, target);
    }

    public void ClearGrouping()
    {
        _groupColumns.Clear();
        _grouping = null;
        NormalizeGroupingFreeze();
        RebuildModels(preserveScroll: true);
        GroupingChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SortBy(int columnIndex, bool descending)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        _sortColumn = columnIndex;
        _descending = descending;
        RebuildModels(preserveScroll: true);
    }

    public void ScrollToColumn(string header)
    {
        int column = _columns.FindIndex(item => string.Equals(item.Header, header, StringComparison.OrdinalIgnoreCase));
        if (column < 0)
        {
            return;
        }

        bool pinned = _pinnedColumns.Contains(column);
        TreeDataGrid? grid = pinned ? _frozenGrid : _dataGrid;
        int local = pinned ? _pinnedColumns.IndexOf(column) : _dataColumns.IndexOf(column);
        if (grid is not null && local >= 0)
        {
            grid.ColumnHeadersPresenter?.BringIntoView(local);
            grid.Focus();
        }
    }

    public bool IsPinned(int columnIndex) => _pinnedColumns.Contains(columnIndex);

    public bool IsColumnVisible(int columnIndex) =>
        columnIndex >= 0 && columnIndex < _columns.Count && !_hiddenColumns.Contains(columnIndex);

    /// <summary>Shows or hides a column without changing its order, pin or grouping.</summary>
    public void SetColumnVisible(int columnIndex, bool visible)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        bool changed = visible ? _hiddenColumns.Remove(columnIndex) : _hiddenColumns.Add(columnIndex);
        if (changed)
        {
            RebuildModels(preserveScroll: true);
        }
    }

    public void SetAllColumnsVisible(bool visible)
    {
        _hiddenColumns.Clear();
        if (!visible)
        {
            for (int i = 0; i < _columns.Count; i++)
            {
                _hiddenColumns.Add(i);
            }
        }

        RebuildModels(preserveScroll: true);
    }

    public IReadOnlyList<int> PinnedColumns => _pinnedColumns;

    public void TogglePin(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        bool wasPinned = _pinnedColumns.Remove(columnIndex);
        _autoPinnedByGrouping.Remove(columnIndex);
        _columnOrder.Remove(columnIndex);
        if (wasPinned)
        {
            // Unpinned columns start right after the remaining frozen block.
            _columnOrder.Insert(Math.Min(_pinnedColumns.Count, _columnOrder.Count), columnIndex);
            _lastAction = $"unpinned {_columns[columnIndex].Header}";
        }
        else
        {
            _pinnedColumns.Add(columnIndex);
            _columnOrder.Insert(_pinnedColumns.Count - 1, columnIndex);
            _lastAction = $"pinned {_columns[columnIndex].Header}";
        }

        RebuildModels(preserveScroll: true);
        StatusChanged?.Invoke(this, _lastAction);
    }

    public void MoveColumn(int from, int to)
    {
        if (from < 0 || to < 0 || from >= _columnOrder.Count || to >= _columnOrder.Count || from == to)
        {
            return;
        }

        int pinnedCount = _pinnedColumns.Count;
        if ((from < pinnedCount) != (to < pinnedCount))
        {
            return;
        }

        int column = _columnOrder[from];
        _columnOrder.RemoveAt(from);
        _columnOrder.Insert(to, column);
        if (pinnedCount > 0)
        {
            _pinnedColumns.Clear();
            _pinnedColumns.AddRange(_columnOrder.Take(pinnedCount));
        }

        RebuildModels(preserveScroll: true);
    }

    public void MoveColumnTo(int fromColumn, int toColumn)
    {
        if (fromColumn == toColumn)
        {
            return;
        }

        bool fromPinned = _pinnedColumns.Contains(fromColumn);
        bool toPinned = _pinnedColumns.Contains(toColumn);
        if (fromPinned != toPinned)
        {
            return;
        }

        int from = _columnOrder.IndexOf(fromColumn);
        int to = _columnOrder.IndexOf(toColumn);
        MoveColumn(from, to);
    }

    public void ExpandAll()
    {
        if (_grouping is null)
        {
            return;
        }

        ApplyGroupingLayoutChange(() => _grouping.SetAllExpanded(true));
    }

    public void CollapseAll()
    {
        if (_grouping is null)
        {
            return;
        }

        ApplyGroupingLayoutChange(() => _grouping.SetAllExpanded(false));
    }

    public void ClearAllFilters()
    {
        if (_columnFilters.Count == 0)
        {
            return;
        }

        _columnFilters.Clear();
        RebuildModels(preserveScroll: true);
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildModels(bool preserveScroll = false, double restoreOffset = -1)
    {
        if (_table is null)
        {
            _rows.SetProvider(null, 0);
            _visibleRows.Clear();
            _frozenSource?.Dispose();
            _dataSource?.Dispose();
            _frozenSource = null;
            _dataSource = null;
            if (_frozenGrid is not null)
            {
                _frozenGrid.Model = null;
            }

            if (_dataGrid is not null)
            {
                _dataGrid.Model = null;
            }

            return;
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        double offset = restoreOffset >= 0 ? restoreOffset : preserveScroll ? GetVerticalOffset() : 0;

        IReadOnlyList<TableRow> baseRows = _table.Rows.Count > 0 ? _table.Rows : _table.FilteredRows;
        _visibleRows.Clear();
        foreach (TableRow row in baseRows)
        {
            if (MatchesSearch(row) && MatchesColumnFilters(row))
            {
                _visibleRows.Add(row);
            }
        }

        _rows.SetProvider(null, 0);
        if (_groupColumns.Count > 0)
        {
            string[] expandedPaths = _grouping is null ? [] : [.. _grouping.ExpandedPaths];
            List<TableRow> ordered = ResultGridGroupPlanBuilder.OrderRows(
                _visibleRows,
                _groupColumns,
                _sortColumn,
                _descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);

            _grouping = new ResultGridVirtualGrouping(_groupColumns);
            _grouping.SetRows(ordered);
            _grouping.SetColumnHeaders(_table.Headers);
            _grouping.SetSummaries(_table, BuildGroupSummaries());
            // Rebuilding (sort, regroup, filter reset) must not fold the tree back up:
            // the expanded paths describe what the user opened and stay valid while the
            // same group keys exist in the new layout.
            _grouping.RestoreExpandedPaths(expandedPaths);

            _rows.SetProvider(MaterializeGroupedRow, _grouping.TotalRows);
        }
        else
        {
            _grouping = null;
            if (_sortColumn >= 0)
            {
                var comparer = new JustyBase.Helpers.CustomResultComparer(
                    _table.TypeCodes[_sortColumn],
                    _sortColumn);
                _visibleRows.Sort((left, right) =>
                {
                    int result = comparer.Compare(left, right);
                    return _descending ? -result : result;
                });
            }

            _rows.SetProvider(
                index => index >= 0 && index < _visibleRows.Count
                    ? ResultGridRow.Data(_visibleRows[index], index + 1)
                    : ResultGridRow.Placeholder,
                _visibleRows.Count);
        }

        BuildSources();
        UpdateSummary();
        stopwatch.Stop();
        _lastBuildMs = (int)stopwatch.ElapsedMilliseconds;
        _lastAction = $"{_visibleRows.Count:N0} rows";
        StatusChanged?.Invoke(this, _lastAction);

        if (offset > 0)
        {
            Dispatcher.UIThread.Post(() => SetVerticalOffset(offset), DispatcherPriority.Loaded);
        }
    }

    private Dictionary<int, ColumnSummaryType> BuildGroupSummaries()
    {
        var result = new Dictionary<int, ColumnSummaryType>();
        foreach ((int column, HashSet<ColumnSummaryType> values) in _aggregates)
        {
            if (values.Count > 0)
            {
                result[column] = values.First();
            }
        }

        return result;
    }

    private bool MatchesSearch(TableRow row)
    {
        if (_search.Length == 0)
        {
            return true;
        }

        foreach (object? value in row.Fields)
        {
            string text = value?.ToString() ?? string.Empty;
            bool match = _containsSearch
                ? text.Contains(_search, StringComparison.OrdinalIgnoreCase)
                : text.StartsWith(_search, StringComparison.OrdinalIgnoreCase);
            if (match)
            {
                return true;
            }
        }

        return false;
    }

    private bool MatchesColumnFilters(TableRow row)
    {
        foreach ((int column, HashSet<object?> values) in _columnFilters)
        {
            object? value = row.Fields[column];
            if (!values.Contains(value))
            {
                return false;
            }
        }

        return true;
    }

    private void BuildSources()
    {
        if (_dataGrid is null || _frozenGrid is null)
        {
            return;
        }

        _frozenGrid.Model = null;
        _dataGrid.Model = null;
        _frozenSource?.Dispose();
        _dataSource?.Dispose();

        _dataColumns = [.. _columnOrder.Where(column =>
            !_pinnedColumns.Contains(column) && !_hiddenColumns.Contains(column))];

        List<int> visiblePinned = [.. _pinnedColumns.Where(column => !_hiddenColumns.Contains(column))];

        _frozenSource = visiblePinned.Count > 0
            ? new TreeDataGridCore.FlatTreeDataGridSource<ResultGridRow>(_rows)
            : null;
        if (_frozenSource is not null)
        {
            foreach (int column in visiblePinned)
            {
                _frozenSource.Columns.Add(CreateValueColumn(column));
            }

            _frozenGrid.PresentationOptions = CreatePresentationOptions(visiblePinned);
            _frozenGrid.Model = _frozenSource;
            _frozenGrid.ContextMenu = GridContextMenu;
        }
        else
        {
            _frozenGrid.PresentationOptions = CreatePresentationOptions([]);
        }

        _dataSource = new TreeDataGridCore.FlatTreeDataGridSource<ResultGridRow>(_rows);
        foreach (int column in _dataColumns)
        {
            _dataSource.Columns.Add(CreateValueColumn(column));
        }

        _dataGrid.PresentationOptions = CreatePresentationOptions(_dataColumns);
        _dataGrid.Model = _dataSource;
        _dataGrid.ContextMenu = GridContextMenu;
        UpdateSplitLayout();
        Dispatcher.UIThread.Post(AttachScrollSync, DispatcherPriority.Loaded);
    }

    private TreeDataGridCore.Models.ValueColumn<ResultGridRow, string> CreateValueColumn(int columnIndex)
    {
        var valueColumn = TreeDataGridCore.Models.ValueColumn<ResultGridRow, string>.FromDelegate(
            BuildHeader(columnIndex),
            row => row.IsGroup
                ? row.AggregateText(columnIndex)
                : row.Row is not null
                    ? ColumnText(row.Row, columnIndex)
                    : string.Empty,
            ColumnKey(columnIndex),
            width: new CoreGridLength(ColumnWidth(columnIndex)),
            options: new TreeDataGridCore.Models.ColumnOptions<ResultGridRow> { CanUserSortColumn = false });
        valueColumn.PresentationKey = ColumnKey(columnIndex);
        valueColumn.SortDirection = columnIndex == _sortColumn
            ? _descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending
            : null;
        return valueColumn;
    }

    private List<int> VisiblePinnedColumns() =>
        [.. _pinnedColumns.Where(column => !_hiddenColumns.Contains(column))];

    private double FrozenWidth()
    {
        List<int> visiblePinned = VisiblePinnedColumns();
        if (visiblePinned.Count == 0)
        {
            return 0;
        }

        // A resize changes TreeDataGrid's realized column width, not ColumnWidth() (the
        // configured value). Always size the frozen split from the realized widths, otherwise
        // resizing a pinned column leaves an empty gap (or overlaps the scrollable grid).
        if (_frozenGrid?.Columns is IReadOnlyList<Avalonia.Controls.Models.TreeDataGrid.IColumn> columns &&
            columns.Count == visiblePinned.Count)
        {
            double realized = columns.Sum(static column => column.ActualWidth);
            if (realized > 0.5)
            {
                return realized;
            }
        }

        return visiblePinned.Sum(ColumnWidth);
    }

    private void UpdateSplitLayout()
    {
        if (_layout is null)
        {
            return;
        }

        double width = FrozenWidth();
        _appliedFrozenWidth = width;
        string frozenWidth = width.ToString(CultureInfo.InvariantCulture);
        _layout.ColumnDefinitions = new ColumnDefinitions($"{frozenWidth},*");
        bool hasPinned = VisiblePinnedColumns().Count > 0;
        if (_frozenGrid is not null)
        {
            _frozenGrid.IsVisible = hasPinned;
        }

        if (_frozenSummaryHost is not null)
        {
            _frozenSummaryHost.IsVisible = _aggregates.Count > 0 && hasPinned;
        }
    }

    private string ColumnText(TableRow row, int columnIndex) =>
        columnIndex >= 0 && columnIndex < _columns.Count && columnIndex < row.Fields.Length
            ? _columns[columnIndex].Format(row.Fields[columnIndex])
            : string.Empty;

    // ------------------------------------------------------------------
    // Summary row
    // ------------------------------------------------------------------

    private void UpdateSummary()
    {
        if (_dataSummaryScroll is null || _table is null)
        {
            return;
        }

        bool hasAggregates = _aggregates.Count > 0;
        if (_frozenSummaryHost is not null)
        {
            _frozenSummaryHost.IsVisible = hasAggregates && _pinnedColumns.Count > 0;
        }

        if (_dataSummaryHost is not null)
        {
            _dataSummaryHost.IsVisible = hasAggregates;
        }

        if (!hasAggregates)
        {
            // No selected aggregates: collapse row 1 to zero instead of removing it.
            if (_summaryHeight > 0)
            {
                _summaryHeight = 0;
                _layout!.RowDefinitions = new RowDefinitions("*,0");
            }

            _frozenSummaryCells.Clear();
            _dataSummaryCells.Clear();
            _frozenSummaryPanel?.Children.Clear();
            _dataSummaryScroll.Content = new StackPanel { Orientation = Orientation.Horizontal };
            return;
        }

        int lineCount = Math.Max(1, _aggregates.Values.Max(static values => values.Count));
        double height = Math.Max(SummaryMinHeight, lineCount * SummaryLineHeight + 4);
        if (Math.Abs(height - _summaryHeight) > 0.5)
        {
            _summaryHeight = height;
            _layout!.RowDefinitions = new RowDefinitions($"*,{_summaryHeight.ToString(CultureInfo.InvariantCulture)}");
        }

        _frozenSummaryCells.Clear();
        _dataSummaryCells.Clear();
        if (_frozenSummaryPanel is not null)
        {
            _frozenSummaryPanel.Children.Clear();
            foreach (int column in VisiblePinnedColumns())
            {
                Border cell = CreateSummaryCell(SummaryLines(column), ColumnWidth(column));
                _frozenSummaryCells.Add(cell);
                _frozenSummaryPanel.Children.Add(cell);
            }
        }

        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (int column in _dataColumns)
        {
            Border cell = CreateSummaryCell(SummaryLines(column), ColumnWidth(column));
            _dataSummaryCells.Add(cell);
            panel.Children.Add(cell);
        }

        _dataSummaryScroll.Content = panel;
        UpdateSplitLayout();
        SyncSummaryWidths();
        SyncSummaryOffset();
    }

    /// <summary>
    /// Keeps the summary strip in lockstep with the grid. The strip is a separate
    /// horizontal viewport (TreeDataGrid has no footer row), so it tracks both the
    /// horizontal scroll offset and the real width of every realised column, including
    /// widths the user changed by dragging a header separator.
    /// </summary>
    private void SyncSummaryWidths()
    {
        SyncSummaryWidths(_frozenGrid, _frozenSummaryCells);
        SyncSummaryWidths(_dataGrid, _dataSummaryCells);
    }

    private static void SyncSummaryWidths(TreeDataGrid? grid, List<Border> cells)
    {
        if (grid?.Columns is not IReadOnlyList<Avalonia.Controls.Models.TreeDataGrid.IColumn> columns ||
            columns.Count != cells.Count)
        {
            return;
        }

        for (int i = 0; i < columns.Count; i++)
        {
            double width = columns[i].ActualWidth;
            if (width <= 0)
            {
                continue;
            }

            Border cell = cells[i];
            if (Math.Abs(cell.Width - width) > 0.5)
            {
                cell.Width = width;
            }
        }
    }

    private void SyncSummaryOffset()
    {
        if (_dataSummaryScroll is not null && _dataScroll is not null)
        {
            _dataSummaryScroll.Offset = new Vector(_dataScroll.Offset.X, 0);
        }
    }

    private void OnGridLayoutUpdated(object? sender, EventArgs e)
    {
        SyncSummaryWidths();
        SyncSummaryOffset();

        // Re-layout the frozen split only when a realized pinned column width actually
        // changed; the guard keeps this from looping on its own ColumnDefinitions update.
        double width = FrozenWidth();
        if (Math.Abs(width - _appliedFrozenWidth) > 0.5)
        {
            UpdateSplitLayout();
        }
    }

    private Border CreateSummaryCell(IReadOnlyList<string> lines, double width)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (lines.Count == 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = string.Empty,
                Classes = { "summaryCellText" },
                TextAlignment = TextAlignment.Right,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            });
        }
        else
        {
            foreach (string line in lines)
            {
                var block = new TextBlock
                {
                    Text = line,
                    Height = SummaryLineHeight,
                    Classes = { "summaryCellText", "active" },
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Right,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                content.Children.Add(block);
            }
        }

        var border = new Border
        {
            Classes = { "summaryCell" },
            Width = width,
            Height = _summaryHeight,
            Child = content,
        };

        if (lines.Count > 1)
        {
            ToolTip.SetTip(border, string.Join(Environment.NewLine, lines));
        }

        return border;
    }

    /// <summary>The drag label lives in a popup layer above the GROUP BY panel.</summary>
    internal bool IsDragGhostVisible => _dragPopup?.IsOpen == true;

    internal string DragGhostText => _dragGhostText?.Text ?? string.Empty;

    internal Rect DragGhostRect => _dragPopup?.PlacementRect ?? default;

    internal bool DragGhostUsesAnchoredPlacement =>
        _dragPopup?.Placement == PlacementMode.AnchorAndGravity;

    public IReadOnlyList<string> SummaryLines(int columnIndex)
    {
        if (_table is null ||
            columnIndex < 0 ||
            columnIndex >= _columns.Count ||
            !_aggregates.TryGetValue(columnIndex, out HashSet<ColumnSummaryType>? aggregates) ||
            aggregates.Count == 0)
        {
            return [];
        }

        var stats = new JustyBase.Models.Tools.TableRowStats(_table, _visibleRows, columnIndex);
        var lines = new List<string>(aggregates.Count);
        foreach (ColumnSummaryType aggregate in aggregates)
        {
            string text = FormatAggregate(stats, aggregate, _table, columnIndex);
            if (text.Length > 0)
            {
                lines.Add(text);
            }
        }

        return lines;
    }

    private static string FormatAggregate(
        JustyBase.Models.Tools.TableRowStats stats,
        ColumnSummaryType type,
        TableOfSqlResults table,
        int columnIndex)
    {
        int scale = table.GetNumericScale(columnIndex);
        string format = $"N{(scale <= 0 ? 2 : scale)}";
        CultureInfo culture = CultureInfo.CurrentCulture;
        return type switch
        {
            ColumnSummaryType.Sum => $"\u03a3 {stats.Sum.ToString(format, culture)}",
            ColumnSummaryType.Count => $"# {stats.NotNullCnt.ToString("N0", culture)}",
            ColumnSummaryType.Average when stats.NotNullCnt > 0 =>
                $"\u03bc {(stats.Sum / stats.NotNullCnt).ToString(format, culture)}",
            ColumnSummaryType.Min when stats.MinOfColumn.HasValue =>
                $"min {stats.MinOfColumn.Value.ToString(format, culture)}",
            ColumnSummaryType.Max when stats.MaxOfColumn.HasValue =>
                $"max {stats.MaxOfColumn.Value.ToString(format, culture)}",
            ColumnSummaryType.Distinct => $"D {stats.DistinctCnt.ToString("N0", culture)}",
            _ => string.Empty
        };
    }

    // ------------------------------------------------------------------
    // Scroll sync
    // ------------------------------------------------------------------

    private void AttachScrollSync()
    {
        if (_dataGrid is null)
        {
            return;
        }

        _dataScroll = FindBodyScroll(_dataGrid);
        _frozenScroll = _frozenGrid is { IsVisible: true } ? FindBodyScroll(_frozenGrid) : null;

        if (_frozenScroll is not null)
        {
            _frozenScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            _frozenScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _frozenScroll.ScrollChanged -= OnFrozenScroll;
            _frozenScroll.ScrollChanged += OnFrozenScroll;
        }

        if (_dataScroll is not null)
        {
            _dataScroll.ScrollChanged -= OnDataScroll;
            _dataScroll.ScrollChanged += OnDataScroll;
        }

        if (_frozenScroll is not null && _dataScroll is not null)
        {
            _frozenScroll.Offset = _frozenScroll.Offset.WithY(_dataScroll.Offset.Y);
        }

        SyncSummaryOffset();
        SyncSummaryWidths();
    }

    private void OnFrozenScroll(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncingScroll || _frozenScroll is null || _dataScroll is null)
        {
            return;
        }

        _syncingScroll = true;
        try
        {
            _dataScroll.Offset = _dataScroll.Offset.WithY(_frozenScroll.Offset.Y);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private void OnDataScroll(object? sender, ScrollChangedEventArgs e)
    {
        SyncSummaryOffset();

        if (_syncingScroll || _frozenScroll is null || _dataScroll is null)
        {
            return;
        }

        _syncingScroll = true;
        try
        {
            _frozenScroll.Offset = _frozenScroll.Offset.WithY(_dataScroll.Offset.Y);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private static ScrollViewer? FindBodyScroll(TreeDataGrid grid) =>
        grid.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .OrderByDescending(static viewer => viewer.Bounds.Height)
            .FirstOrDefault();

    public double GetVerticalOffset() => _dataScroll?.Offset.Y ?? 0;

    public void SetVerticalOffset(double offset)
    {
        if (_dataScroll is not null)
        {
            _dataScroll.Offset = _dataScroll.Offset.WithY(offset);
        }

        if (_frozenScroll is not null)
        {
            _frozenScroll.Offset = _frozenScroll.Offset.WithY(offset);
        }
    }

    // ------------------------------------------------------------------
    // Diagnostics
    // ------------------------------------------------------------------

    public string BuildStatusText()
    {
        int realized = _dataGrid?.GetVisualDescendants().OfType<TreeDataGridRow>().Count() ?? 0;
        return $"{_visibleRows.Count:N0} rows \u00b7 {_groupColumns.Count} group level(s) \u00b7 " +
            $"{_rows.Count:N0} rendered \u00b7 {realized} realized \u00b7 {_lastBuildMs} ms \u00b7 {_lastAction}";
    }

    void IDisposable.Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_dataGrid is not null)
        {
            _dataGrid.LayoutUpdated -= OnGridLayoutUpdated;
        }

        if (_frozenGrid is not null)
        {
            _frozenGrid.LayoutUpdated -= OnGridLayoutUpdated;
            _frozenGrid.Model = null;
        }

        if (_dataScroll is not null)
        {
            _dataScroll.ScrollChanged -= OnDataScroll;
        }

        if (_frozenScroll is not null)
        {
            _frozenScroll.ScrollChanged -= OnFrozenScroll;
        }

        _frozenSource?.Dispose();
        _dataSource?.Dispose();
    }
}





