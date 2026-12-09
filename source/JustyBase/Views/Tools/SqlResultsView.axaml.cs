// =============================================================================
// SqlResultsView code-behind - thin adapter around ResultGridControl.
//
// The TreeDataGrid host owns sorting, grouping, filters, aggregates and selection. This
// file keeps the application shell: toolbar hooks, find bar, grouping chips, row details,
// export/clipboard commands and the view bridge used by the view model during bulk loads.
// =============================================================================

using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using JustyBase.Common.Contracts;
using JustyBase.Controls.ResultGrid;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Helpers;
using JustyBase.Models;
using JustyBase.Services;
using JustyBase.Services.ResultGrid;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

public sealed partial class SqlResultsView : UserControl, ISqlResultsViewBridge
{
    // Upward pointer travel (top-level pixels) before a header drag reveals the GROUP BY
    // bar. Vertical jitter during a horizontal reorder must not turn into a grouping drop.
    private const double HeaderDragEnterThreshold = 6;

    private readonly IResultGridStatsService _statsService;
    private readonly IResultGridSelectionService _selectionService;
    private readonly ISimpleLogger _simpleLogger;
    private readonly DispatcherTimer _searchTimer;

    private SqlResultsViewModel? _boundViewModel;
    private TableOfSqlResults? _boundTable;
    private bool _syncingGroups;
    private bool _headerDragging;
    private bool _headerDragEntered;
    private int _previousSelectedRows = -1;
    private Flyout? _copiedNoticeFlyout;
    private Dictionary<string, (Control Host, string Message)> _flyoutOnControls = [];
    private Border? _draggedGroupChip;
    private TopLevel? _chipDragTop;
    private int _sidebarDragColumn = -1;
    private Point _sidebarDragStart;
    private Control? _sidebarDropRow;

    public SqlResultsView(ISqlResultsViewServices services)
    {
        _statsService = services.StatsService;
        _selectionService = services.SelectionService;
        _simpleLogger = services.SimpleLogger;
        _searchTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(220), DispatcherPriority.Background, OnSearchTimerTick);

        InitializeComponent();

        TriggerSearchTimerCommand = new RelayCommand(TriggerSearchTimer);
        ShowFlyoutCommand = new RelayCommand<string>(ShowCopiedFlyout);
        ChangeColumVisiblityCommand = new RelayCommand<string>(_ => { /* column visibility is not exposed yet */ });

        ResultGrid.SelectionChanged += OnGridSelectionChanged;
        ResultGrid.CellDoubleTapped += OnGridCellDoubleTapped;
        ResultGrid.ColumnHeaderDoubleTapped += OnGridColumnHeaderDoubleTapped;
        ResultGrid.StatusChanged += OnGridStatusChanged;
        ResultGrid.FilterChanged += OnGridFilterChanged;
        ResultGrid.GroupingChanged += OnGridGroupingChanged;
        ResultGrid.HeaderDragStarted += OnGridHeaderDragStarted;
        ResultGrid.HeaderDragMoved += OnGridHeaderDragMoved;
        ResultGrid.HeaderDragEnded += OnGridHeaderDragEnded;
        ResultGrid.ColumnHeaderDropped += OnGridColumnHeaderDropped;
        ResultGrid.GridContextMenu = ResultGrid.ContextMenu;
        WireContextMenu();

        Initialized += OnInitialized;
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    private void OnAttachedToVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e) => BindViewModel();

    private void OnInitialized(object? sender, EventArgs e)
    {
        _flyoutOnControls = new Dictionary<string, (Control, string)>
        {
            { "CopyAsCsvClipboard|button", (copyClipboardBt, "Copied") },
            { "CopyAsExcelFileClipboard|button", (copyXlsToClipboard, "Copied") },
            { "OpenAsExcelFileClipboard|button", (openAsXlsx, "Opening started") },
            { "SaveAsExcelFile|button", (openAsXlsx, "Saved") },
            { "CopyAsHtml|button", (copyAsHtml, "Copied") },
            { "ERROR", (this, "Error") },
        };
        BindViewModel();
    }

    private void OnDataContextChanged(object? sender, EventArgs e) => BindViewModel();

    private void OnDetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _searchTimer.Stop();
        UnbindViewModel();
    }

    private void BindViewModel()
    {
        var current = DataContext as SqlResultsViewModel;
        if (ReferenceEquals(_boundViewModel, current))
        {
            return;
        }

        UnbindViewModel();
        _boundViewModel = current;
        if (current is null)
        {
            return;
        }

        current.ViewBridge = this;
        current.PropertyChanged += OnViewModelPropertyChanged;
        current.GroupedColumns.CollectionChanged += OnGroupedColumnsChanged;
        ResultGrid.GridContextMenu = ResultGrid.ContextMenu;
        SyncTable();
        SyncGroupColumnsFromViewModel();
        UpdateGroupingPanelVisibility();
    }

    private void UnbindViewModel()
    {
        if (_boundViewModel is null)
        {
            return;
        }

        _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _boundViewModel.GroupedColumns.CollectionChanged -= OnGroupedColumnsChanged;
        if (ReferenceEquals(_boundViewModel.ViewBridge, this))
        {
            _boundViewModel.ViewBridge = null;
        }

        _boundViewModel = null;
        UpdateGroupingPanelVisibility();
        if (_boundTable is not null)
        {
            _boundTable.FilteredRows.CollectionChanged -= OnRowsChanged;
            _boundTable = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SqlResultsViewModel.CurrentResultsTable) or "GridItems")
        {
            SyncTable();
        }
        else if (e.PropertyName == nameof(SqlResultsViewModel.GridVisible) && _boundViewModel?.GridVisible == true)
        {
            ResultGrid.Focus();
        }
        else if (e.PropertyName == nameof(SqlResultsViewModel.HasError))
        {
            UpdateGroupingPanelVisibility();
        }
        else if (e.PropertyName == nameof(SqlResultsViewModel.ColumnSidebarFilter))
        {
            RefreshColumnItems();
        }
    }

    private void SyncTable()
    {
        if (_boundViewModel?.CurrentResultsTable is not { } table)
        {
            return;
        }

        if (!ReferenceEquals(table, _boundTable))
        {
            if (_boundTable is not null)
            {
                _boundTable.FilteredRows.CollectionChanged -= OnRowsChanged;
            }

            _boundTable = table;
            _boundTable.FilteredRows.CollectionChanged += OnRowsChanged;
            ResultGrid.SetTable(table);
            SyncGroupColumnsFromViewModel();
            RefreshColumnItems();
            if (_boundViewModel.IsFindVisible)
            {
                ApplyFindQuery(_boundViewModel.FindText);
            }

            return;
        }

        ResultGrid.RefreshData();
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Bulk loads can raise Reset once per batch; defer so the grid lays out once
        // after the collection is complete.
        Dispatcher.UIThread.Post(
            () =>
            {
                if (ReferenceEquals(sender, _boundTable?.FilteredRows))
                {
                    ResultGrid.RefreshData();
                }
            },
            DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------
    // Search / find
    // ------------------------------------------------------------------

    private void TriggerSearchTimer()
    {
        if (_boundViewModel is null)
        {
            return;
        }

        _searchTimer.Stop();
        if (string.IsNullOrWhiteSpace(_boundViewModel.SearchText))
        {
            ApplySearchNow();
            return;
        }

        _searchTimer.Start();
    }

    private void OnSearchTimerTick(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        ApplySearchNow();
    }

    private void ApplySearchNow()
    {
        if (_boundViewModel is not { } vm)
        {
            return;
        }

        ResultGrid.ApplySearch(vm.SearchText, contains: true);
        vm.RowsLoadingMessage = $"{ResultGrid.VisibleRowCount:N0} rows";
        if (vm.IsFindVisible)
        {
            ApplyFindQuery(vm.FindText);
        }
    }

    private void ApplyFindQuery(string query)
    {
        ResultGrid.ClearFind();
        ResultGrid.Find(query, forward: true);
        UpdateFindSummary();
    }

    private void UpdateFindSummary()
    {
        if (_boundViewModel is not { } vm)
        {
            return;
        }

        int count = ResultGrid.FindMatchCount;
        vm.FindResultSummary = count > 0
            ? $"{Math.Max(0, ResultGrid.CurrentFindIndex) + 1} of {count}"
            : string.Empty;
    }

    // ------------------------------------------------------------------
    // Grouping
    // ------------------------------------------------------------------

    private void OnGroupedColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_syncingGroups)
        {
            SyncGroupColumnsFromViewModel();
        }

        UpdateGroupingPanelVisibility();
    }

    /// <summary>
    /// The GROUP BY bar is only useful when grouping is active, but it is also the drop
    /// target for drag-to-group. Like the VS Code result grid, reveal it while a header is
    /// dragged and hide it again otherwise so it does not waste a permanent strip.
    /// </summary>
    private void UpdateGroupingPanelVisibility()
    {
        GroupingPanelBorder.IsVisible =
            _boundViewModel is { HasError: false } vm &&
            (vm.GroupedColumns.Count > 0 || (_headerDragging && _headerDragEntered));
    }

    private void OnGridHeaderDragStarted(object? sender, EventArgs e)
    {
        _headerDragging = true;
        _headerDragEntered = false;
        GroupingPanelBorder.Classes.Set("dragOver", false);
        UpdateGroupingPanelVisibility();
    }

    private void OnGridHeaderDragMoved(object? sender, ResultGridHeaderDragEventArgs e)
    {
        if (!_headerDragEntered && e.UpwardDistance >= HeaderDragEnterThreshold)
        {
            _headerDragEntered = true;
            UpdateGroupingPanelVisibility();
            // Measure the revealed bar in this pass so the highlight and the drop hit
            // test agree immediately, without waiting for the next pointer move.
            GroupingPanelBorder.UpdateLayout();
        }

        bool over = false;
        if (_headerDragEntered &&
            TopLevel.GetTopLevel(this) is { } top &&
            top.TranslatePoint(e.TopLevelPosition, ResultGrid) is { } gridPoint)
        {
            // The top-level point is stable, unlike the grid-relative position captured
            // before a dropped panel shifted the grid.
            over = IsOverGroupingPanel(gridPoint);
        }

        GroupingPanelBorder.Classes.Set("dragOver", over);
    }

    private void OnGridHeaderDragEnded(object? sender, EventArgs e)
    {
        _headerDragging = false;
        _headerDragEntered = false;
        GroupingPanelBorder.Classes.Set("dragOver", false);
        UpdateGroupingPanelVisibility();
    }

    private void SyncGroupColumnsFromViewModel()
    {
        if (_boundViewModel?.CurrentResultsTable is not { } table)
        {
            return;
        }

        List<int> indices = [];
        foreach (string name in _boundViewModel.GroupedColumns)
        {
            int index = table.Headers.IndexOf(name);
            if (index >= 0)
            {
                indices.Add(index);
            }
        }

        if (indices.SequenceEqual(ResultGrid.GroupColumns))
        {
            return;
        }

        _syncingGroups = true;
        try
        {
            ResultGrid.SetGroupColumns(indices);
        }
        finally
        {
            _syncingGroups = false;
        }
    }

    private void OnGridGroupingChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not { } vm || _syncingGroups)
        {
            return;
        }

        _syncingGroups = true;
        try
        {
            vm.GroupedColumns.Clear();
            foreach (string header in ResultGrid.GroupColumnHeaders)
            {
                vm.GroupedColumns.Add(header);
            }
        }
        finally
        {
            _syncingGroups = false;
        }
    }

    private void OnGridColumnHeaderDropped(object? sender, ResultGridColumnDroppedEventArgs e)
    {
        if (!IsOverGroupingPanel(e.Position))
        {
            return;
        }

        if (e.ColumnIndex >= 0 &&
            e.ColumnIndex < ResultGrid.Columns.Count &&
            !ResultGrid.GroupColumns.Contains(e.ColumnIndex))
        {
            ResultGrid.ToggleGroup(e.ColumnIndex);
        }
    }

    /// <summary>
    /// True when the pointer is anywhere inside the revealed GROUP BY bar, including its
    /// bottom edge. The whole bar is a drop target: entering it from the grid side must
    /// activate it immediately, not only once the pointer passes its vertical midpoint.
    /// </summary>
    private bool IsOverGroupingPanel(Point position)
    {
        if (!GroupingPanelBorder.IsVisible)
        {
            return false;
        }

        Point? local = ResultGrid.TranslatePoint(position, GroupingPanelBorder);
        if (local is { } point &&
            GroupingPanelBorder.Bounds.Width > 0 &&
            GroupingPanelBorder.Bounds.Height > 0)
        {
            return point.X >= 0 && point.Y >= 0 &&
                   point.X <= GroupingPanelBorder.Bounds.Width &&
                   point.Y <= GroupingPanelBorder.Bounds.Height;
        }

        // This very drag may have revealed the panel, so it has no measured bounds yet;
        // a drop above the grid is unambiguously on the grouping panel.
        return position.Y < 0;
    }

    // ------------------------------------------------------------------
    // Grouping chip reorder
    // ------------------------------------------------------------------

    private void OnGroupChipPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Name: "GroupChip" } chip ||
            FindAncestor<Button>(e.Source) is not null)
        {
            return;
        }

        _draggedGroupChip = chip;
        chip.Opacity = 0.5;
        _chipDragTop = TopLevel.GetTopLevel(this);
        if (_chipDragTop is not null)
        {
            _chipDragTop.AddHandler(PointerMovedEvent, OnGroupChipPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            _chipDragTop.AddHandler(PointerReleasedEvent, OnGroupChipPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        e.Handled = true;
    }

    private void OnGroupChipPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_draggedGroupChip is null)
        {
            return;
        }

        Border? target = FindGroupChipAt(e.GetPosition(GroupingPanelBorder));
        foreach (Border chip in GroupChips())
        {
            chip.BorderThickness = ReferenceEquals(chip, target) ? new Thickness(2) : new Thickness(1);
        }

        e.Handled = true;
    }

    private void OnGroupChipPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_draggedGroupChip is null)
        {
            DetachChipDrag();
            return;
        }

        string? source = _draggedGroupChip.Tag as string;
        string? target = FindGroupChipAt(e.GetPosition(GroupingPanelBorder))?.Tag as string;
        DetachChipDrag();

        if (source is not null && target is not null && !string.Equals(source, target, StringComparison.Ordinal))
        {
            _boundViewModel?.MoveGroup(source, target);
        }

        e.Handled = true;
    }

    private IEnumerable<Border> GroupChips() => GroupingPanelBorder.GetVisualDescendants()
        .OfType<Border>()
        .Where(border => border.Name == "GroupChip");

    private Border? FindGroupChipAt(Point point)
    {
        foreach (Border chip in GroupChips())
        {
            Point? origin = chip.TranslatePoint(default, GroupingPanelBorder);
            if (origin is { } location && new Rect(location, chip.Bounds.Size).Contains(point))
            {
                return chip;
            }
        }

        return null;
    }

    private static T? FindAncestor<T>(object? source) where T : Visual
    {
        for (Visual? current = source as Visual; current is not null; current = current.GetVisualParent())
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    private void DetachChipDrag()
    {
        if (_draggedGroupChip is not null)
        {
            _draggedGroupChip.Opacity = 1;
        }

        foreach (Border chip in GroupChips())
        {
            chip.BorderThickness = new Thickness(1);
        }

        _draggedGroupChip = null;
        if (_chipDragTop is not null)
        {
            _chipDragTop.RemoveHandler(PointerMovedEvent, OnGroupChipPointerMoved);
            _chipDragTop.RemoveHandler(PointerReleasedEvent, OnGroupChipPointerReleased);
            _chipDragTop = null;
        }
    }

    // ------------------------------------------------------------------
    // Selection, row details, stats
    // ------------------------------------------------------------------

    private void OnGridSelectionChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not { } vm)
        {
            return;
        }

        var selectedRows = ResultGrid.GetSelectedRows();
        vm.SelectedItems = selectedRows.Cast<object>().ToList();
        TableRow? currentRow = ResultGrid.GetRowAt(ResultGrid.CurrentRowIndex);
        vm.SelInd = currentRow is null ? -1 : vm.CurrentResultsTable.GetRowIndex(currentRow);

        int cellCount = ResultGrid.GetSelectedCells().Count;
        ResultGridSelectionChangePlan plan = _selectionService.BuildSelectionChangePlan(
            cellCount,
            selectedRows.Count,
            _previousSelectedRows);
        string status = plan.StatusMessage;
        if (cellCount > 0)
        {
            status = CalculateSelectedCellsStats()?.ToDisplayString() ?? status;
        }

        GridSelectionChangedCommand?.Execute(status);

        if (plan.IsSingleCellSelection)
        {
            vm.SetSingleCellSelectionSummary();
        }

        _previousSelectedRows = plan.UpdatedPreviousSelectedCount;
        if (plan.ShouldRefreshRowDetails || selectedRows.Count > 0)
        {
            RefreshRowView();
        }

        UpdateSelectedColumnCells();
        TriggerStatsUpdate();
    }

    private void OnGridCellDoubleTapped(object? sender, ResultGridCellEventArgs e)
    {
        // Non-raw mode formats the value as a SQL literal: text is quoted, numbers keep no
        // thousand separators and use the invariant culture.
        GridDoubleClickCommand?.Execute(new GridDoubleClickArg(e.Row.Fields[e.ColumnIndex] ?? e.Text, false, FocusEditor: true));
    }

    /// <summary>Double-clicking a column header inserts the column name into the active SQL document.</summary>
    private void OnGridColumnHeaderDoubleTapped(object? sender, string e)
    {
        if (!string.IsNullOrEmpty(e))
        {
            // The column name is an identifier, so it is inserted verbatim instead of SQL-quoted.
            // Focus goes back to the editor: the user double-clicked to complete typing a query.
            GridDoubleClickCommand?.Execute(new GridDoubleClickArg(e, true, FocusEditor: true));
        }
    }

    private void OnGridStatusChanged(object? sender, string e)
    {
        if (_boundViewModel is { } vm && !string.IsNullOrEmpty(e))
        {
            vm.RowsLoadingMessage = e;
        }
    }

    private void OnGridFilterChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is { } vm && vm.IsFindVisible)
        {
            ApplyFindQuery(vm.FindText);
        }
    }

    private void RefreshRowView()
    {
        if (_boundViewModel is not { } vm)
        {
            return;
        }

        IReadOnlyList<TableRow> rows = ResultGrid.GetSelectedRows();
        vm.SelectedItems = rows.Cast<object>().ToList();
        vm.RefreshRowDetails();
    }

    private void UpdateSelectedColumnCells()
    {
        if (_boundViewModel is not { } vm)
        {
            return;
        }

        int column = ResultGrid.CurrentColumnIndex;
        if (column < 0)
        {
            vm.SelectedColumnCells = Array.Empty<object>();
            return;
        }

        var values = new List<object?>();
        foreach (TableCellSelection cell in ResultGrid.GetSelectedCells())
        {
            if (cell.Column == column &&
                ResultGrid.GetRowAt(cell.Row) is { } row &&
                column < row.Fields.Length)
            {
                values.Add(row.Fields[column]);
            }
        }

        vm.SelectedColumnCells = values;
    }

    private void TriggerStatsUpdate()
    {
        _statsService.ScheduleStatsUpdate(UpdateSelectedCellsStats);
    }

    private void UpdateSelectedCellsStats()
    {
        if (_boundViewModel is not { } vm)
        {
            return;
        }

        CellStatsResult? stats = CalculateSelectedCellsStats();
        if (stats is not null)
        {
            vm.StatsText = stats.ToDisplayString();
        }
    }

    private CellStatsResult? CalculateSelectedCellsStats()
    {
        if (_boundViewModel is not { } vm || vm.CurrentResultsTable is not { } table)
        {
            return null;
        }

        var raw = new List<(int ColumnIndex, int RowIndex, object? Value, TypeCode TypeCode)>();
        foreach (TableCellSelection cell in ResultGrid.GetSelectedCells())
        {
            if (ResultGrid.GetRowAt(cell.Row) is not { } row)
            {
                continue;
            }

            int rowIndex = table.GetRowIndex(row);
            if (rowIndex < 0)
            {
                continue;
            }

            TypeCode typeCode = cell.Column >= 0 && cell.Column < table.TypeCodes.Count
                ? table.TypeCodes[cell.Column]
                : TypeCode.Object;
            raw.Add((cell.Column, rowIndex, row.Fields[cell.Column], typeCode));
        }

        return _statsService.CalculateStatsFromRawData(raw, table);
    }

    // ------------------------------------------------------------------
    // Context menu and copy
    // ------------------------------------------------------------------

    private void WireContextMenu()
    {
        if (ResultGrid.ContextMenu is null)
        {
            return;
        }

        foreach (MenuItem item in EnumerateMenuItems(ResultGrid.ContextMenu))
        {
            switch (item.Header as string)
            {
                case "Copy selection with headers":
                    item.Click += (_, _) => CopySelectionWithHeadersToClipboard();
                    break;
                case "Copy cell value":
                    item.Click += (_, _) => CopyContextCellValue();
                    break;
                case "Copy column name":
                    item.Click += (_, _) => CopyContextColumnName();
                    break;
                case "TSV values":
                    item.Click += (_, _) => CopyContextRowAs(ResultGridRowCopyFormat.Tsv);
                    break;
                case "Markdown table":
                    item.Click += (_, _) => CopyContextRowAs(ResultGridRowCopyFormat.Markdown);
                    break;
                case "JSON object":
                    item.Click += (_, _) => CopyContextRowAs(ResultGridRowCopyFormat.Json);
                    break;
                case "SQL INSERT":
                    item.Click += (_, _) => CopyContextRowAs(ResultGridRowCopyFormat.SqlInsert);
                    break;
                case "Sort ascending":
                    item.Click += (_, _) => SortContextColumn(descending: false);
                    break;
                case "Sort descending":
                    item.Click += (_, _) => SortContextColumn(descending: true);
                    break;
                case "Filter by this value":
                    item.Click += (_, _) => FilterByContextValue();
                    break;
                case "Clear filter for this column":
                    item.Click += (_, _) =>
                    {
                        int column = ResultGrid.ContextColumnIndex;
                        if (column >= 0)
                        {
                            ResultGrid.ClearColumnFilterFor(column);
                        }
                    };
                    break;
                case "Hide this column":
                    item.Click += (_, _) => HideContextColumn();
                    break;
                case "Clear all column filters":
                    item.Click += (_, _) => ResultGrid.ClearAllFilters();
                    break;
                case "Group/ungroup current column":
                    item.Click += (_, _) => ResultGrid.ToggleGroup(ResultGrid.CurrentColumnIndex);
                    break;
                case "Expand all groups":
                    item.Click += (_, _) => ResultGrid.ExpandAll();
                    break;
                case "Collapse all groups":
                    item.Click += (_, _) => ResultGrid.CollapseAll();
                    break;
            }
        }
    }

    private static IEnumerable<MenuItem> EnumerateMenuItems(ItemsControl menu)
    {
        foreach (object? item in menu.Items)
        {
            if (item is MenuItem menuItem)
            {
                yield return menuItem;
                foreach (MenuItem child in EnumerateMenuItems(menuItem))
                {
                    yield return child;
                }
            }
        }
    }

    private void CopySelectionWithHeadersToClipboard()
    {
        string text = ResultGrid.BuildSelectionText(includeHeaders: true);
        if (text.Length > 0)
        {
            Copy1Command?.Execute(text);
        }
    }

    // ------------------------------------------------------------------
    // Cell/column actions from the result grid context menu
    // ------------------------------------------------------------------

    private void CopyText(string text)
    {
        if (text.Length > 0)
        {
            Copy1Command?.Execute(text);
        }
    }

    private void CopyContextCellValue()
    {
        int row = ResultGrid.ContextRowIndex;
        int column = ResultGrid.ContextColumnIndex;
        if (row >= 0 && column >= 0)
        {
            CopyText(ResultGrid.BuildCellText(row, column));
        }
    }

    private void CopyContextColumnName()
    {
        int column = ResultGrid.ContextColumnIndex;
        if (column >= 0 && column < ResultGrid.Columns.Count)
        {
            CopyText(ResultGrid.Columns[column].Header);
        }
    }

    private void CopyContextRowAs(ResultGridRowCopyFormat format)
    {
        int row = ResultGrid.ContextRowIndex;
        if (row >= 0)
        {
            CopyText(ResultGrid.BuildRowText(row, format));
        }
    }

    private void SortContextColumn(bool descending)
    {
        int column = ResultGrid.ContextColumnIndex;
        if (column >= 0)
        {
            ResultGrid.SortBy(column, descending);
        }
    }

    private void FilterByContextValue()
    {
        int row = ResultGrid.ContextRowIndex;
        int column = ResultGrid.ContextColumnIndex;
        if (row >= 0 && column >= 0)
        {
            ResultGrid.FilterByValue(column, ResultGrid.BuildCellText(row, column));
        }
    }

    private void HideContextColumn()
    {
        int column = ResultGrid.ContextColumnIndex;
        if (column >= 0)
        {
            ResultGrid.SetColumnVisible(column, false);
            RefreshColumnItems();
        }
    }

    private async Task CopyAllRowsToClipboardAsync()
    {
        try
        {
            if (_boundViewModel is not { } vm)
            {
                return;
            }

            IReadOnlyList<string> headers = ResultGrid.Columns.Select(static column => column.Header).ToList();
            string text = await vm.BuildAllRowsClipboardTextAsync(headers);
            if (text.Length > 0)
            {
                await vm.Clipboard.SetTextAsync(text);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
        }
    }

    // ------------------------------------------------------------------
    // Flyout helpers
    // ------------------------------------------------------------------

    private void ShowCopiedFlyout(string? action)
    {
        if (action is not null && _flyoutOnControls.TryGetValue(action, out (Control Host, string Message) target))
        {
            ShowCopiedFlyout(target.Host, target.Message);
        }
    }

    private void ShowCopiedFlyout(Control host, string message = "Copied!", bool fail = false)
    {
        if (_copiedNoticeFlyout is null)
        {
            _copiedNoticeFlyout = new Flyout
            {
                Content = new TextBlock
                {
                    Text = message,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                },
            };
        }
        else if (_copiedNoticeFlyout.Content is TextBlock textBlock)
        {
            textBlock.Text = message;
        }

        if (fail)
        {
            _copiedNoticeFlyout.FlyoutPresenterClasses.Add("Fail");
        }
        else
        {
            _copiedNoticeFlyout.FlyoutPresenterClasses.Remove("Fail");
        }

        _copiedNoticeFlyout.ShowAt(host);
        Dispatcher.UIThread.Post(
            async () =>
            {
                try
                {
                    await Task.Delay(2000);
                    _copiedNoticeFlyout.Hide();
                }
                catch (ObjectDisposedException ex)
                {
                    _simpleLogger.TrackError(ex, isCrash: false);
                }
            },
            DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------
    // ISqlResultsViewBridge
    // ------------------------------------------------------------------

    public void CollapseAllGroups() => ResultGrid.CollapseAll();

    public void ExpandAllGroups() => ResultGrid.ExpandAll();

    public void RemoveGroupByColumnName(string columnName)
    {
        if (_boundViewModel?.CurrentResultsTable is not { } table)
        {
            return;
        }

        int index = table.Headers.IndexOf(columnName);
        if (index >= 0 && ResultGrid.GroupColumns.Contains(index))
        {
            ResultGrid.ToggleGroup(index);
        }
    }

    public void ClearGrouping() => ResultGrid.ClearGrouping();

    public void ClearAllFilters() => ResultGrid.ClearAllFilters();

    public void RecalculateSummaryValues()
    {
        // The host rebuilds the pinned summary as part of every model rebuild.
    }

    public void InvalidateSummaryLayout()
    {
        // Widths are recomputed when the columns are rebuilt.
    }

    public void RefreshColumns()
    {
        if (_boundViewModel?.CurrentResultsTable is { } table)
        {
            ResultGrid.SetTable(table);
        }
    }

    public void SuspendGridBinding() => ResultGrid.SuspendUpdates();

    public void PrepareGridBindingSwap()
    {
        // Selection is rebuilt from the row identity by the host on resume.
    }

    public void ResumeGridBinding(bool clearSelection = false)
    {
        ResultGrid.ResumeUpdates(refresh: true);
        if (clearSelection)
        {
            ResultGrid.ClearSelection();
        }
    }

    public double GetGridVerticalOffset() => ResultGrid.GetVerticalOffset();

    public void RestoreGridVerticalOffset(double offset) => ResultGrid.SetVerticalOffset(offset);

    public void SetVirtualGroupingMode(bool enabled, int groupColumnIndex = -1, string labelSample = "")
    {
        // Grouping is a single TreeDataGrid with one scroll surface; no mode switch is needed.
    }

    public int FindNext(string query)
    {
        ResultGrid.Find(query, forward: true);
        UpdateFindSummary();
        return ResultGrid.FindMatchCount;
    }

    public int FindPrevious(string query)
    {
        ResultGrid.Find(query, forward: false);
        UpdateFindSummary();
        return ResultGrid.FindMatchCount;
    }

    public int RefreshFind(string query)
    {
        ApplyFindQuery(query);
        return ResultGrid.FindMatchCount;
    }

    public void CopySelectionWithHeaders() => CopySelectionWithHeadersToClipboard();

    public void ScrollToColumn(string columnName) => ResultGrid.ScrollToColumn(columnName);

    // ------------------------------------------------------------------
    // Left column panel (replaces the old "go to column" autocomplete)
    // ------------------------------------------------------------------

    /// <summary>
    /// Rebuilds the sidebar rows from the grid's current column model, applying the
    /// "Find column" filter. Hidden columns stay in the list with an unchecked box.
    /// </summary>
    private void RefreshColumnItems()
    {
        if (_boundViewModel is null)
        {
            return;
        }

        foreach (ColumnSidebarItem old in _boundViewModel.ColumnSidebarItems)
        {
            old.PropertyChanged -= OnColumnSidebarItemPropertyChanged;
        }

        string query = _boundViewModel.ColumnSidebarFilter.Trim();
        var items = new List<ColumnSidebarItem>();
        // Use ColumnOrder, not the original header index: the panel mirrors what the grid
        // shows, so a reorder performed either here or on the headers is reflected here.
        foreach (int columnIndex in ResultGrid.ColumnOrder)
        {
            ResultGridColumn column = ResultGrid.Columns[columnIndex];
            if (query.Length > 0 &&
                !column.Header.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var item = new ColumnSidebarItem(
                column.Index,
                column.Header,
                column.Badge,
                column.TypeClass,
                ResultGrid.IsColumnVisible(column.Index));
            item.PropertyChanged += OnColumnSidebarItemPropertyChanged;
            items.Add(item);
        }

        _boundViewModel.ColumnSidebarItems = new ObservableCollection<ColumnSidebarItem>(items);
    }

    private void OnColumnSidebarItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ColumnSidebarItem.IsVisible) &&
            sender is ColumnSidebarItem item)
        {
            ResultGrid.SetColumnVisible(item.Index, item.IsVisible);
        }
    }

    private void OnColumnSidebarItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index } || index < 0 || index >= ResultGrid.Columns.Count)
        {
            return;
        }

        // A hidden column cannot be scrolled to, so reveal it first.
        if (!ResultGrid.IsColumnVisible(index))
        {
            ResultGrid.SetColumnVisible(index, true);
            RefreshColumnItems();
        }

        ResultGrid.ScrollToColumn(ResultGrid.Columns[index].Header);
    }

    public void SetAllColumnsVisible(bool visible)
    {
        ResultGrid.SetAllColumnsVisible(visible);
        RefreshColumnItems();
    }

    // ------------------------------------------------------------------
    // Sidebar drag-to-reorder (the grip on the left of each column row)
    // ------------------------------------------------------------------

    private void OnSidebarGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control grip ||
            !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed ||
            grip.Tag is not int column)
        {
            return;
        }

        _sidebarDragColumn = column;
        _sidebarDragStart = e.GetPosition(this);
        e.Pointer.Capture(grip);
        e.Handled = true;
    }

    private void OnSidebarGripMoved(object? sender, PointerEventArgs e)
    {
        if (_sidebarDragColumn < 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Vector delta = e.GetPosition(this) - _sidebarDragStart;
        if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
        {
            return;
        }

        Control? target = FindSidebarRowAt(e);
        if (!ReferenceEquals(target, _sidebarDropRow))
        {
            ClearSidebarDropTarget();
            _sidebarDropRow = target;
            if (target is not null)
            {
                target.Classes.Add("sidebarDropTarget");
            }
        }

        e.Handled = true;
    }

    private void OnSidebarGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        int source = _sidebarDragColumn;
        Control? target = _sidebarDropRow;
        ClearSidebarDropTarget();
        _sidebarDragColumn = -1;

        if (source >= 0 && target is not null && target.Tag is int destination)
        {
            ReorderColumn(source, destination);
            e.Handled = true;
        }
    }

    private Control? FindSidebarRowAt(PointerEventArgs e)
    {
        foreach (Control row in ColumnSidebarBorder.GetVisualDescendants()
                     .OfType<Control>()
                     .Where(control => control.Classes.Contains("columnSidebarRow")))
        {
            Point position = e.GetPosition(row);
            if (new Rect(row.Bounds.Size).Contains(position))
            {
                return row;
            }
        }

        return null;
    }

    private void ClearSidebarDropTarget()
    {
        if (_sidebarDropRow is not null)
        {
            _sidebarDropRow.Classes.Remove("sidebarDropTarget");
            _sidebarDropRow = null;
        }
    }

    /// <summary>Moves a column in the grid and keeps the sidebar in sync.</summary>
    public void ReorderColumn(int fromColumn, int toColumn)
    {
        if (fromColumn == toColumn)
        {
            return;
        }

        ResultGrid.MoveColumnTo(fromColumn, toColumn);
        RefreshColumnItems();
    }

    public void FocusFind()
    {
        findTextBox?.Focus();
        findTextBox?.SelectAll();
    }

    public void ApplySearch(string text, bool contains)
    {
        ResultGrid.ApplySearch(text, contains);
    }
}
