// =============================================================================
// SqlResultsView code-behind — thin adapter that wires DataGrid controls to the
// view model and to dedicated grid services. Grid logic lives elsewhere:
//
//  - grouping / filter-search / selection stats / sorting : SqlResultsViewModel
//  - copy text building                                   : IDataGridClipboardService
//  - selection / stats / keyboard / grouping plans        : JustyBase.Services.DataGrid
//  - column + header template construction                : SqlResultsView.Columns.cs
//
// What remains here is genuine view plumbing: event wiring, control lookups,
// flyouts, row details, summary-row presentation and bridge wiring.
// =============================================================================

using Avalonia.Collections;
using Avalonia.Controls.DataGridFiltering;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.VisualTree;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using JustyBase.Common.Contracts;
using JustyBase.Behaviors;
using JustyBase.Converters;
using JustyBase.Helpers;
using JustyBase.Models;
using JustyBase.PluginCommon.Contracts;
using JustyBase.Services;
using JustyBase.Services.DataGrid;
using JustyBase.ViewModels;
using JustyBase.ViewModels.Tools;
using System.ComponentModel;

namespace JustyBase.Views.Tools;

public sealed partial class SqlResultsView : UserControl, ISqlResultsViewBridge
{
    private readonly SummaryRowPresenter _summaryRowPresenter;
    private readonly IResultGridSearchService _searchService;
    private readonly IResultGridSummaryRefreshService _summaryRefreshService;
    private readonly IResultGridSummaryScrollService _summaryScrollService;
    private readonly IResultGridSelectionService _selectionService;
    private readonly IResultGridDoubleTapService _doubleTapService;
    private readonly IDataGridClipboardService _clipboardService;
    private readonly IResultGridGroupingService _groupingService;
    private readonly IResultGridGroupingDragService _groupingDragService;
    private readonly IResultGridColumnReorderService _columnReorderService;
    private readonly IResultGridGroupExpandCollapseService _groupExpandCollapseService;
    private readonly IResultGridStatsService _statsService;
    private readonly IResultGridKeyboardService _keyboardService;
    private readonly IMessageForUserTools _messageForUserTools;
    private readonly ISimpleLogger _simpleLogger;
    private readonly Dictionary<int, double> _lastColumnWidths = [];
    private object[] _selectedRowsBeforeBindingSuspension = [];
    private SqlResultsViewModel? _boundViewModel;

    public SqlResultsView(ISqlResultsViewServices services)
    {
        _summaryRowPresenter = new SummaryRowPresenter(services.SummaryRowService);
        _searchService = services.SearchService;
        _summaryRefreshService = services.SummaryRefreshService;
        _summaryScrollService = services.SummaryScrollService;
        _selectionService = services.SelectionService;
        _doubleTapService = services.DoubleTapService;
        _clipboardService = services.ClipboardService;
        _groupingService = services.GroupingService;
        _groupingDragService = services.GroupingDragService;
        _columnReorderService = services.ColumnReorderService;
        _groupExpandCollapseService = services.GroupExpandCollapseService;
        _statsService = services.StatsService;
        _keyboardService = services.KeyboardService;
        _messageForUserTools = services.MessageForUserTools;
        _simpleLogger = services.SimpleLogger;
        InitializeComponent();
        ResultDataGrid.Initialized += DataGrid_Initialized;
        ResultDataGrid.ClipboardCopyMode = DataGridClipboardCopyMode.None;
        // Result columns are sorted by the view model; stop the grid from sorting the view
        // as well (a header click used to reset the grouped view twice).
        ResultDataGrid.SortingAdapterFactory = ResultGridSortingAdapterFactory.Instance;
#if LOCAL_PRODATAGRID
        // Local ProDataGrid builds expose an opt-out from one CollectionChanged subscription per
        // group. Result grids rebuild the whole grouped view on every change, so those
        // subscriptions only cost time. The NuGet build predates the property and keeps its
        // default behaviour.
        ResultDataGrid.TrackGroupItemChanges = false;
        ConfigureDefaultGroupExpansion();
#endif
        Initialized += SqlResultsView_Initialized;
        DataContextChanged += SqlResultsView_DataContextChanged;
        DetachedFromVisualTree += SqlResultsView_DetachedFromVisualTree;
        rowDetailsDataGrid.Initialized += RowDetailsDataGrid_Initialized;

        ResultDataGrid.KeyDown += DataGrid_KeyDown; // Handle grid keyboard shortcuts
        ResultDataGrid.SelectionChanged += DataGrid_SelectionChanged;
        ResultDataGrid.DoubleTapped += DataGrid_DoubleTapped;
        this.CopySelectionWithHeadersOptions.Command = new RelayCommand(CopyWithHeadersAsPlainText);
        ConfigureColumnAutocomplete();
        ResultDataGrid.LoadingRow += DataGrid_LoadingRow;
        // Cells are realized after LoadingRow and recycled independently, so the per-cell group
        // marks (label rail, aggregate muting) must be applied when each cell appears.
        ResultDataGrid.CellPrepared += ResultDataGrid_CellPrepared;
        ResultDataGrid.Sorting += ResultDataGrid_Sorting;
        ResultDataGrid.LoadingRowGroup += DataGrid_LoadingRowGroup;
        // Tunnel phase so a click on a virtual group row never reaches the grid's own
        // cell/row-header selection pipeline with a row that is about to be invalidated.
        ResultDataGrid.AddHandler(
            PointerPressedEvent,
            ResultDataGrid_VirtualGroupPointerPressed,
            RoutingStrategies.Tunnel);
        rowDetailsDataGrid.DoubleTapped += DataGrid_DoubleTapped;
        TriggerSearchTimerCommand = new RelayCommand(TriggerSearchTimer);

        ConfigureGroupingPanelDropBehavior();
    }

#if LOCAL_PRODATAGRID
    /// <summary>
    /// Result grids group tens of thousands of distinct values, so the grid starts every
    /// group collapsed once a grouping exceeds a small header threshold. Small
    /// groupings (categories, regions) keep their rows visible. The NuGet build predates
    /// the properties and keeps its default behaviour.
    /// </summary>
    private void ConfigureDefaultGroupExpansion()
    {
        ResultDataGrid.DefaultGroupExpansion = DataGridGroupExpansion.CollapsedAboveThreshold;
        ResultDataGrid.DefaultGroupExpansionGroupThreshold = 60;
    }
#endif

    private void ConfigureColumnAutocomplete()
    {
        if (columnAutoComplet is null)
        {
            return;
        }

        columnAutoComplet.GotFocus += (_, _) => EnsureColumnAutocompleteDropDown();
        columnAutoComplet.ItemFilter = new AutoCompleteFilterPredicate<object?>((search, item) => FilterColumnAutocomplete(search, item));
    }

    private static bool FilterColumnAutocomplete(string? typedValue, object? item)
    {
        if (string.IsNullOrWhiteSpace(typedValue))
        {
            return true;
        }

        return item?.ToString()?.Contains(typedValue.Trim(), StringComparison.OrdinalIgnoreCase) == true;
    }

    private void EnsureColumnAutocompleteDropDown()
    {
        if (columnAutoComplet is null || !string.IsNullOrWhiteSpace(columnAutoComplet.Text))
        {
            return;
        }

        columnAutoComplet.Text = " ";
        columnAutoComplet.IsDropDownOpen = true;
    }

    private void ConfigureGroupingPanelDropBehavior()
    {
        var groupingPanel = this.FindControl<Border>("GroupingPanelBorder");
        if (groupingPanel == null)
        {
            return;
        }

        var dropBehavior = new Behaviors.GroupingPanelDropBehavior
        {
            ColumnNameDataFormat = _columnNameDataFormat,
            GroupByColumnAction = OnGroupByColumnRequested
        };
        Avalonia.Xaml.Interactivity.Interaction.GetBehaviors(groupingPanel).Add(dropBehavior);
    }

    private void OnGroupByColumnRequested(string columnName)
    {
        if (DataContext is SqlResultsViewModel vm && !vm.GroupedColumns.Contains(columnName))
        {
            vm.ToggleGroupByColumn(columnName, _groupingService);
        }
    }

    public Action RecalculateSummaryValuesAction => RefreshSummaryRowWidths;

    /// <summary>
    /// Invalidates cached summary alignment measurements after the data or column layout changed.
    /// </summary>
    public void InvalidateSummaryLayout()
    {
        _summaryScrollService.InvalidateRowHeaderWidthCache();
    }

    /// <summary>
    /// Refreshes the summary row widths to match current column widths
    /// </summary>
    private void RefreshSummaryRowWidths()
    {
        if (DataContext is SqlResultsViewModel vm &&
            _summaryRefreshService.ShouldRefreshSummaryRow(vm.ShowSummaryRow, ResultDataGrid.Columns.Count))
        {
            RecalculateSummaryValues();
        }
    }

    private ScrollViewer? _summaryScrollViewer;

    private void SetupSummaryRowSync()
    {
        _summaryScrollViewer = this.FindControl<ScrollViewer>("SummaryScrollViewer");

        // Initialize the behavior with the scroll service
        var behavior = Avalonia.Xaml.Interactivity.Interaction.GetBehaviors(ResultDataGrid)
            .OfType<SummaryRowSyncBehavior>()
            .FirstOrDefault();

        behavior?.Initialize(_summaryScrollService);

        RefreshSummaryRowWidths();
    }



    /// <summary>
    /// Recalculates summary values for all columns that have summaries enabled
    /// </summary>
    /// <summary>
    /// Refreshes the summary row below the grid. In flat virtual grouping the grid is bound to
    /// the virtual view (not a <see cref="DataGridCollectionView"/>), so the row set comes from
    /// the grouped table and group-header aggregates come from the virtual group index.
    /// </summary>
    private void RecalculateSummaryValues()
    {
        if (DataContext is not SqlResultsViewModel vm || CurrentResultsTable?.FilteredRows == null)
            return;

        var summaryPanel = this.FindControl<StackPanel>("SummaryRowPanel");
        if (summaryPanel == null || ResultDataGrid.Columns.Count == 0)
            return;

        double spacerWidth = _summaryScrollService.GetFirstColumnSpacerWidth(ResultDataGrid, _summaryScrollViewer);

        if (vm.IsVirtualGrouping)
        {
            _summaryRowPresenter.BuildSummaryRow(
                summaryPanel,
                ResultDataGrid.Columns,
                CurrentResultsTable,
                vm.GetVisibleRowsForSummary(),
                vm.ColumnSummaries,
                spacerWidth);
            return;
        }

        // The grid may not be bound yet (e.g. a search/filter fires before
        // results load): ItemsSource is then null or not a collection view.
        // Clear stale summary cells so SuspendGridBinding() (ItemsSource=null)
        // does not leave the previous result set visible.
        DataGridCollectionView? collectionView = GridCollectionView;
        if (collectionView is null)
        {
            summaryPanel.Children.Clear();
            return;
        }

        // Summaries reflect the currently visible rows (filtered collection view). When the
        // grouping plan windowed the view, the window only holds the first groups; the summary
        // must still cover the whole result, which the plan keeps in Rows.
        IReadOnlyList<TableRow> visibleRows = vm.LastGroupPlan is { IsWindowed: true } windowedPlan
            ? windowedPlan.Rows
            : collectionView.Cast<object>().OfType<TableRow>().ToList();

        _summaryRowPresenter.BuildSummaryRow(
            summaryPanel,
            ResultDataGrid.Columns,
            CurrentResultsTable,
            visibleRows,
            vm.ColumnSummaries,
            spacerWidth);

        // Update SummaryRowValues for binding (still used for visibility)
        vm.SummaryRowValues = new ObservableCollection<string>();

        // Also update group header summaries if grouped
        if (_summaryRefreshService.ShouldRefreshGroupHeaderSummaries(vm.ColumnSummaries.Count, GetGroupCount()))
        {
            _summaryRowPresenter.UpdateGroupHeaderSummaries(
                ResultDataGrid,
                CurrentResultsTable,
                collectionView,
                vm.ColumnSummaries,
                vm.LastGroupPlan);
        }

        // Behavior handles scrolling
        // SyncSummaryRowScroll(GetCurrentGridHorizontalOffset());
    }

    private int GetGroupCount()
    {
        return GridCollectionView?.Groups?.Count ?? 0;
    }




    /// <summary>
    /// Exposes <see cref="MoveGroup"/> as a delegate property so XAML can bind
    /// it with a compiled binding (method groups require reflection binding,
    /// which is not Native AOT compatible).
    /// </summary>
    public Action<string, string> MoveGroupAction => _moveGroupAction ??= MoveGroup;
    private Action<string, string>? _moveGroupAction;

    public void MoveGroup(string sourceColName, string targetColName)
    {
        if (!_groupingDragService.TryCreateMoveRequest(sourceColName, targetColName, out var moveRequest))
        {
            return;
        }

        if (DataContext is SqlResultsViewModel vm)
        {
            vm.MoveGroup(moveRequest.SourceColumnName, moveRequest.TargetColumnName, _groupingService);
        }
    }

    private void SqlResultsView_Initialized(object? sender, EventArgs e)
    {
        BindViewBridge();
        // Setup summary row scroll sync behavior
        // do not remove this, the behavior is responsible for syncing scroll of summary row and grid, and it needs the view bridge to access scroll viewers
        SetupSummaryRowSync();
        _flyoutOnControls = new Dictionary<string, (Control, string)>()
        {
            { "CopyAsCsvClipboard|button", (copyClipboardBt, "Copied")},
            { "CopyAsExcelFileClipboard|button", (copyXlsToClipboard, "Copied")},
            { "OpenAsExcelFileClipboard|button",(openAsXlsx, "Opening started") },
            { "SaveAsExcelFile|button",(openAsXlsx, "Saved") },
            { "CopyAsHtml|button",(copyAsHtml, "Copied") },
            { "ERROR", (this, "Error") }
        };

        ShowFlyoutCommand = new RelayCommand<string>((x) =>
        {
            if (x is not null && _flyoutOnControls.TryGetValue(x, out var flyout))
            {
                ShowCopiedFlyout(flyout.Item1, flyout.Item2);
            }
        });


        ChangeColumVisiblityCommand = new RelayCommand<string>((colname) =>
        {
            foreach (var item in ResultDataGrid.Columns)
            {
                if (item.Header.ToString() == colname)
                {
                    _messageForUserTools.DispatcherActionInstance(() => item.IsVisible = !item.IsVisible);
                    return;
                }
            }
        });
    }

    private void SqlResultsView_DataContextChanged(object? sender, EventArgs e)
    {
        BindViewBridge();
    }

    private void SqlResultsView_DetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        UnbindViewBridge();
    }

    private void BindViewBridge()
    {
        var currentViewModel = DataContext as SqlResultsViewModel;
        if (!ReferenceEquals(_boundViewModel, currentViewModel))
        {
            if (_boundViewModel is not null)
            {
                _boundViewModel.FilteringModel.FilteringChanged -= OnFilteringChanged;
                if (ReferenceEquals(_boundViewModel.ViewBridge, this))
                {
                    _boundViewModel.ViewBridge = null;
                }
            }

            _boundViewModel = currentViewModel;
        }

        if (currentViewModel is not null)
        {
            currentViewModel.ViewBridge = this;
            currentViewModel.FilteringModel.FilteringChanged += OnFilteringChanged;

            // The view model mutates the grid selection (e.g. clears it when a
            // filter leaves a huge selection), so it needs the grid's own list
            // rather than a copy. This cannot be a XAML binding on the root:
            // root bindings are evaluated while InitializeComponent() is still
            // building the tree, before the named ResultDataGrid field exists.
            if (ResultDataGrid is not null)
            {
                currentViewModel.SelectedItems = ResultDataGrid.SelectedItems;
            }
        }
    }

    private void UnbindViewBridge()
    {
        if (_boundViewModel is not null)
        {
            _boundViewModel.FilteringModel.FilteringChanged -= OnFilteringChanged;
            if (ReferenceEquals(_boundViewModel.ViewBridge, this))
            {
                _boundViewModel.ViewBridge = null;
            }
        }

        _boundViewModel = null;
    }

    private void OnFilteringChanged(object? sender, FilteringChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is not SqlResultsViewModel vm)
            {
                return;
            }

            if (vm.IsSpillMode)
            {
                vm.ApplySpillColumnFiltering();
            }
            else
            {
                vm.RowsLoadingMessage = $"{GridCollectionView?.Count ?? 0:N0} rows";
            }

            RefreshSummaryRowWidths();
            vm.RefreshFind();
        }, DispatcherPriority.Background);
    }

    private Dictionary<string, (Control, string)> _flyoutOnControls = [];

    private void DataGridDoubleClicked(object? data, bool rawMode)
    {
        if (data is null)
        {
            return;
        }

        GridDoubleClickCommand?.Execute(new GridDoubleClickArg(data, rawMode));
    }


    private void DataGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var selectedCellsCount = ResultDataGrid.SelectedCells?.Count ?? 0;
        var selectionPlan = _selectionService.BuildSelectionChangePlan(
            selectedCellsCount,
            ResultDataGrid.SelectedItems.Count,
            _prevSelectedCount);
        GridSelectionChangedCommand?.Execute(selectionPlan.StatusMessage);

        if (selectionPlan.IsSingleCellSelection)
        {
            (DataContext as SqlResultsViewModel)?.SetSingleCellSelectionSummary();
            return;
        }

        _prevSelectedCount = selectionPlan.UpdatedPreviousSelectedCount;
        if (selectionPlan.ShouldRefreshRowDetails)
        {
            RefreshRowView();
        }

        TriggerStatsUpdate();
    }
    private int _prevSelectedCount = -1;

    private Flyout? _copiedNoticeFlyout;

    private void ShowCopiedFlyout(Control host, string message = "Copied!", bool fail = false)
    {
        if (_copiedNoticeFlyout == null)
        {
            _copiedNoticeFlyout = new Flyout
            {
                Content = new TextBlock
                {
                    Text = message,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
                }
            };
        }
        else
        {
            if (_copiedNoticeFlyout.Content is TextBlock textBlock)
            {
                textBlock.Text = message;
            }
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


        Dispatcher.UIThread.Post(async () =>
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
            catch (InvalidOperationException ex)
            {
                _simpleLogger.TrackError(ex, isCrash: false);
            }
        }, priority: DispatcherPriority.Background);
    }

    private static readonly Thickness RowHeaderMargin = new(5, 0, 5, 0);

    private void DataGrid_LoadingRow(object? sender, DataGridRowEventArgs e)
    {
        string rowText = ResultGridRowHeaderRules.GetRowHeaderText(e.Row.Index);
        if (e.Row.DataContext is VirtualGroupHeaderRow groupHeader)
        {
            // The expander glyph lives in the group cell, next to the value; the row header
            // keeps the row number like any other row.
            e.Row.Classes.Add("virtualGroupHeader");
            // Indentation and weight per nesting level keep a two-level grouping readable.
            e.Row.Classes.Set("virtualGroupLevel1", groupHeader.Level == 1);
            e.Row.Classes.Set("virtualGroupLevel2", groupHeader.Level >= 2);
            // Group rows are bands, not striped data rows: keeping the stripe class off avoids
            // the odd-row background fighting the header background after recycling.
            e.Row.Classes.Set("odd-row", false);
        }
        else
        {
            e.Row.Classes.Remove("virtualGroupHeader");
            e.Row.Classes.Remove("virtualGroupLevel1");
            e.Row.Classes.Remove("virtualGroupLevel2");
            e.Row.Classes.Set("odd-row", ResultGridRowHeaderRules.IsOddRow(e.Row.Index));
        }

        bool isGroupRow = e.Row.DataContext is VirtualGroupHeaderRow;
        if (e.Row.Header is TextBlock tb)
        {
            tb.Text = rowText;
            tb.FontWeight = isGroupRow ? FontWeight.Bold : FontWeight.Normal;
        }
        else
        {
            e.Row.Header = new TextBlock()
            {
                Text = rowText,
                Margin = RowHeaderMargin,
                FontSize = 12,
                FontWeight = isGroupRow ? FontWeight.Bold : FontWeight.Normal
            };
        }
    }

    /// <summary>
    /// Applies group-row cell marks as each cell container is prepared. Cells are realized after
    /// <see cref="DataGrid_LoadingRow"/> and are recycled on their own, so this is the only place
    /// that can reliably tag them (the row handler sees no cells yet).
    /// </summary>
    private void ResultDataGrid_CellPrepared(object? sender, DataGridCellLifecycleEventArgs e)
    {
        VirtualGroupHeaderRow? groupHeader = e.Row.DataContext as VirtualGroupHeaderRow;
        DataGridCell cell = e.Cell;

        // Flat grouping keeps the label column at the left edge (DisplayIndex 0), so the label
        // cell is the leftmost displayed one.
        bool isLabelCell = groupHeader is not null && e.Column?.DisplayIndex == 0;
        int columnIndex = e.Column is { } column ? ResultDataGrid.Columns.IndexOf(column) : -1;
        bool isAggregateCell = groupHeader?.Aggregates?.ContainsKey(columnIndex) == true;

        cell.Classes.Set("virtualGroupLabelCell", isLabelCell);
        cell.Classes.Set("virtualGroupAggregateCell", isAggregateCell);

        if (isLabelCell)
        {
            double indent = groupHeader!.Level switch
            {
                0 => 0,
                1 => 18,
                _ => 34
            };
            cell.Padding = new Thickness(4 + indent, 0, 4, 0);
        }
        else
        {
            cell.ClearValue(DataGridCell.PaddingProperty);
        }
    }

    private void TriggerStatsUpdate()
    {
        if (CurrentResultsTable is null)
        {
            return;
        }

        _statsService.ScheduleStatsUpdate(UpdateSelectedCellsStats);
    }

    private void UpdateSelectedCellsStats()
    {
        if (DataContext is not SqlResultsViewModel vm)
        {
            return;
        }

        var selectedCells = ResultDataGrid.SelectedCells?.OfType<DataGridCellInfo>().ToList() ?? [];
        vm.UpdateSelectionStats(selectedCells, _statsService);
    }

    private void RowDetailsDataGrid_Initialized(object? sender, EventArgs e)
    {
        if (CurrentResultsTable is null)
            return;
        RefreshRowView();
    }
    private void RefreshRowView()
    {
        while (rowDetailsDataGrid.Columns.Count > 3)
        {
            rowDetailsDataGrid.Columns.RemoveAt(2);
        }

        int selectedCount = _selectionService.GetRowDetailValueColumnCount(ResultDataGrid.SelectedItems.Count);
        if (selectedCount > 0)
        {
            for (int i = 0; i < selectedCount; i++)
            {
                int savedI = i;
                var valCol = new DataGridTextColumn()
                {
                    Header = $"Value {savedI + 1}",
                    MaxWidth = 600,
                    Width = DataGridLength.Auto,
                    Binding = CompiledBindingFactory.OneWayIndexer<RowDetail>(
                        savedI,
                        detail => detail == null || detail.FieldsValues == null || savedI < 0 || savedI >= detail.FieldsValues.Count ? null : detail.FieldsValues[savedI]),
                    IsReadOnly = true,
                    CanUserSort = true,
                    CanUserResize = true
                };
                rowDetailsDataGrid.Columns.Insert(rowDetailsDataGrid.Columns.Count - 1, valCol);
            }
        }
    }

    private void DataGrid_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        var action = _keyboardService.ParseKeyDown(e.Key, e.KeyModifiers);
        if (action == ResultGridKeyboardAction.Copy)
        {
            CopyWithHeadersAsPlainText();
            e.Handled = true;
        }
        else if (action == ResultGridKeyboardAction.CopyAll)
        {
            e.Handled = true;
            _ = Dispatcher.UIThread.InvokeAsync(CopyAllRowsToClipboardAsync, DispatcherPriority.Background);
        }
        else if (action == ResultGridKeyboardAction.Find)
        {
            ShowFindBar();
            e.Handled = true;
        }
        else if (action is ResultGridKeyboardAction.FindNext or ResultGridKeyboardAction.FindPrevious)
        {
            if (DataContext is not SqlResultsViewModel findVm)
            {
                return;
            }
            if (!findVm.IsFindVisible)
            {
                findVm.IsFindVisible = true;
            }
            if (action == ResultGridKeyboardAction.FindNext)
            {
                findVm.FindNextCommand.Execute(null);
            }
            else
            {
                findVm.FindPreviousCommand.Execute(null);
            }
            e.Handled = true;
        }
    }

    private void ShowFindBar()
    {
        if (DataContext is not SqlResultsViewModel findVm)
        {
            return;
        }
        findVm.IsFindVisible = true;
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            findTextBox?.Focus();
            findTextBox?.SelectAll();
        }, DispatcherPriority.Input);
    }

    private async Task CopyAllRowsToClipboardAsync()
    {
        try
        {
            if (DataContext is not SqlResultsViewModel vm)
            {
                return;
            }

            var columnHeaders = ResultDataGrid.Columns.Select(c => c.Header?.ToString() ?? "").ToList();
            string text = await vm.BuildAllRowsClipboardTextAsync(columnHeaders);
            if (!string.IsNullOrEmpty(text))
            {
                if (vm.Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(text);
                }
            }
        }
        catch
        {
            // Best-effort clipboard copy: the grid may be empty or the clipboard busy.
        }
    }

    private void CopyWithHeadersAsPlainText()
    {
        // Prefer ProDataGrid native copy for cell selection ranges.
        if (ResultDataGrid.SelectedCells?.Count > 0)
        {
            var prevCopyMode = ResultDataGrid.ClipboardCopyMode;
            try
            {
                ResultDataGrid.ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader;
                if (ResultDataGrid.CopySelectionToClipboard(DataGridClipboardExportFormat.Text))
                {
                    return;
                }
            }
            finally
            {
                ResultDataGrid.ClipboardCopyMode = prevCopyMode;
            }
        }

        var columnHeaders = ResultDataGrid.Columns.Select(c => c.Header?.ToString() ?? "").ToList();
        string text = _clipboardService.BuildCopyWithHeadersText(
            columnHeaders,
            ResultDataGrid.SelectedItems,
            ResultDataGrid.SelectedItem,
            ResultDataGrid.CurrentColumn?.Header?.ToString(),
            CurrentResultsTable);
        Copy1Command.Execute(text);
    }




    private DataGridCollectionView? GridCollectionView => this.ResultDataGrid.ItemsSource as DataGridCollectionView;

    /// <summary>
    /// Handles a click on a virtual group row before the grid's selection pipeline runs.
    /// The toggle replaces the virtual layout, so it must not run in the middle of the cell's
    /// pointer handling: the row the grid is still holding would be recycled and the grid would
    /// select against a slot that no longer exists (the <c>slot >= 0</c> assert). The press is
    /// marked handled and the toggle runs right after the input pass.
    /// </summary>
    private void ResultDataGrid_VirtualGroupPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not SqlResultsViewModel vm || !vm.IsVirtualGrouping)
        {
            return;
        }

        if (!e.GetCurrentPoint(ResultDataGrid).Properties.IsLeftButtonPressed)
        {
            return;
        }

        VirtualGroupHeaderRow? header = null;
        for (Visual? visual = e.Source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is DataGridRow row)
            {
                header = row.DataContext as VirtualGroupHeaderRow;
                break;
            }

            if (ReferenceEquals(visual, ResultDataGrid))
            {
                break;
            }
        }

        if (header is null)
        {
            return;
        }

        // Only the group cell toggles; the aggregate cells stay inert so a group row can be
        // selected/copied like a normal row without expanding it. In flat mode the label
        // column is moved to DisplayIndex 0.
        DataGridCell? cell = (e.Source as Visual)?.FindAncestorOfType<DataGridCell>(includeSelf: true);
        if (cell?.OwningColumn is not null && cell.OwningColumn.DisplayIndex != 0)
        {
            return;
        }

        string path = header.Path;
        e.Handled = true;
        Dispatcher.UIThread.Post(() => vm.ToggleVirtualGroup(path), DispatcherPriority.Input);
    }

    private void TriggerSearchTimer()
    {
        if (DataContext is SqlResultsViewModel vm)
        {
            if (string.IsNullOrWhiteSpace(vm.SearchText))
            {
                // Clearing the filter is cheap (the pre-filter grouped view is cached), so apply
                // it immediately instead of making the user wait for the typing debounce.
                _searchService.CancelPendingSearch();
                vm.ApplyFilterSearch(_searchService);
                return;
            }

            _searchService.ScheduleSearch(() => vm.ApplyFilterSearch(_searchService));
        }
    }

    /// <summary>
    /// Removes grouping for a specific column - called from ViewModel via view bridge.
    /// </summary>
    private void RemoveGroupByColumnName(string columnName)
    {
        if (DataContext is SqlResultsViewModel vm)
        {
            vm.ToggleGroupByColumn(columnName, _groupingService);
        }
    }

    private void ResultDataGrid_Sorting(object? sender, DataGridColumnEventArgs e)
    {
        var boundColumn = e.Column as DataGridBoundColumn;
        if (boundColumn is null || !ResultGridColumnSortRules.CanApplyCustomSort(boundColumn.CustomSortComparer))
        {
            return;
        }

        if (CurrentResultsTable is null || DataContext is not SqlResultsViewModel)
        {
            return;
        }

        var newDirection = ResultGridColumnSortRules.NextDirection(e.Column.SortDirection);
        ApplyColumnSort(e.Column, newDirection);
        e.Handled = true;
    }

    private void ApplyColumnSort(DataGridColumn targetColumn, ListSortDirection direction)
    {
        if (targetColumn is not DataGridBoundColumn boundColumn ||
            !ResultGridColumnSortRules.CanApplyCustomSort(boundColumn.CustomSortComparer) ||
            CurrentResultsTable is null || DataContext is not SqlResultsViewModel vm)
        {
            return;
        }

        var comparer = (CustomResultComparer)boundColumn.CustomSortComparer;
        // Single-column sort: every other column loses its glyph.
        foreach (var otherColumn in ResultDataGrid.Columns)
        {
            if (!ReferenceEquals(otherColumn, targetColumn))
            {
                otherColumn.SortDirection = null;
            }
        }
        targetColumn.SortDirection = direction;

        vm.ApplyColumnSort(comparer, direction);
    }
    private void DataGrid_LoadingRowGroup(object? sender, DataGridRowGroupHeaderEventArgs e)
    {
        DataGridRowGroupHeader group = e.RowGroupHeader;
        group.IsItemCountVisible = true;
        group.IsPropertyNameVisible = true;
#if LOCAL_PRODATAGRID
        // Local ProDataGrid builds format the property name; native group labels then read
        // "NAME = VALUE (count)" instead of the default "NAME:".
        group.PropertyNameFormat = ResultGridRowHeaderRules.GroupPropertyNameFormat;
#endif
        group.ItemCountFormat = ResultGridRowHeaderRules.GroupItemCountFormat;
    }

    private void DataGrid_DoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid dg)
        {
            return;
        }

        var sourceDataContext = (e.Source as Control)?.DataContext;
        bool headerClicked = e.Source is not Control control || control.DataContext is not TableRow;

        bool shouldHandleHeaderDoubleTap = _doubleTapService.ShouldHandleHeaderDoubleTap(
            headerClicked,
            dg.Name == nameof(rowDetailsDataGrid),
            sourceDataContext is SqlResultsViewModel,
            sourceDataContext is Avalonia.Collections.DataGridCollectionViewGroup);
        if (shouldHandleHeaderDoubleTap)
        {
            DataGridDoubleClicked(_doubleTapService.GetHeaderDoubleTapValue(sourceDataContext), true);
            return;
        }
        else if (dg?.SelectedItem is TableRow row)
        {
            int currentColumnIndex = ResultDataGrid.Columns.IndexOf(ResultDataGrid.CurrentColumn);
            var value = _doubleTapService.GetTableRowDoubleTapValue(row, currentColumnIndex);
            DataGridDoubleClicked(value, false);
        }
        else if (dg?.SelectedItem is RowDetail rowDetail)
        {
            var payload = _doubleTapService.GetRowDetailDoubleTapPayload(rowDetail, dg.CurrentColumn.DisplayIndex, dg.Columns.Count);
            DataGridDoubleClicked(payload.Value, payload.RawMode);
        }
    }

    public void CollapseAllGroups()
    {
        ExecuteGroupOperation(ResultGridGroupOperation.Collapse);
    }

    public void ExpandAllGroups()
    {
        ExecuteGroupOperation(ResultGridGroupOperation.Expand);
    }

    private void ExecuteGroupOperation(ResultGridGroupOperation operation)
    {
        // Workaround for Avalonia DataGrid bug: clear validation state before group operation.
        if (!_groupExpandCollapseService.TryCommitPendingEdit(() => _ = ResultDataGrid.CommitEdit(), TrackGroupOperationError))
        {
            return;
        }

        // Defer operation to allow UI to settle.
        Dispatcher.UIThread.Post(() =>
        {
            _groupExpandCollapseService.TryExecuteGroupOperation(
                operation,
                ResultDataGrid.CollapseAllGroups,
                ResultDataGrid.ExpandAllGroups,
                TrackGroupOperationError);
        }, DispatcherPriority.Background);
    }

    private void TrackGroupOperationError(Exception ex)
    {
        _simpleLogger.TrackError(ex, isCrash: false);
    }

    void ISqlResultsViewBridge.RemoveGroupByColumnName(string columnName)
    {
        RemoveGroupByColumnName(columnName);
    }

    void ISqlResultsViewBridge.RecalculateSummaryValues()
    {
        RecalculateSummaryValues();
    }

    void ISqlResultsViewBridge.RefreshColumns()
    {
        RefreshDataGridColumns();
    }

    void ISqlResultsViewBridge.SuspendGridBinding()
    {
        if (ResultDataGrid is not null)
        {
            _selectedRowsBeforeBindingSuspension = ResultDataGrid.SelectedItems.Cast<object>().ToArray();
            ResultDataGrid.ItemsSource = null!; // clears the grid; the grid accepts null at runtime
        }
    }

    void ISqlResultsViewBridge.PrepareGridBindingSwap()
    {
        // Rebinding directly (without setting ItemsSource to null first) keeps the grid's
        // existing structure alive. ResumeGridBinding still needs the old selection.
        if (ResultDataGrid is not null)
        {
            _selectedRowsBeforeBindingSuspension = ResultDataGrid.SelectedItems.Cast<object>().ToArray();
        }
    }

    private ScrollViewer? GridScrollViewer
        => ResultDataGrid.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    double ISqlResultsViewBridge.GetGridVerticalOffset()
        => GridScrollViewer?.Offset.Y ?? 0;

    void ISqlResultsViewBridge.RestoreGridVerticalOffset(double offset)
    {
        var scrollViewer = GridScrollViewer;
        if (scrollViewer is null)
        {
            return;
        }

        var current = scrollViewer.Offset;
        scrollViewer.Offset = new Vector(current.X, offset);
    }

    void ISqlResultsViewBridge.SetVirtualGroupingMode(bool enabled, int groupColumnIndex, string labelSample)
    {
        // The group label is rendered in the grouping column. Moving it to the left edge and
        // freezing it keeps group headers readable while the user scrolls the remaining columns
        // horizontally (TanStack's sticky group cell).
        if (enabled)
        {
            if (_virtualGroupingColumnIndex >= 0 &&
                _virtualGroupingColumnIndex != groupColumnIndex &&
                (uint)_virtualGroupingColumnIndex < (uint)ResultDataGrid.Columns.Count)
            {
                // A second grouping level or a regroup while the flat layout is already active:
                // put the previous label column back before moving the new one to the edge.
                DataGridColumn previous = ResultDataGrid.Columns[_virtualGroupingColumnIndex];
                previous.DisplayIndex = Math.Min(_virtualGroupingColumnIndex, ResultDataGrid.Columns.Count - 1);
                if (_virtualGroupingColumnMinWidth is { } previousMinWidth)
                {
                    previous.MinWidth = previousMinWidth;
                    _virtualGroupingColumnMinWidth = null;
                }
            }

            _virtualGroupingColumnIndex = groupColumnIndex;
            if ((uint)groupColumnIndex < (uint)ResultDataGrid.Columns.Count)
            {
                DataGridColumn labelColumn = ResultDataGrid.Columns[groupColumnIndex];
                labelColumn.DisplayIndex = 0;
                // Column width comes from the header ("STATUS"), but the label cell shows
                // "STATUS = CANCELLED (25,000)". Measure the widest label of the layout plus
                // the deepest indentation so no label is cut off; the user can still resize.
                _virtualGroupingColumnMinWidth ??= labelColumn.MinWidth;
                labelColumn.MinWidth = Math.Max(
                    _virtualGroupingColumnMinWidth.Value,
                    MeasureVirtualGroupLabel(labelSample));
            }

            // Group rows are single bands: a label plus aggregates, not a table of empty
            // cells. Suppressing the vertical lines keeps them from being cut into a grid
            // while the data rows keep their horizontal separators.
            _gridLinesBeforeVirtualGrouping ??= ResultDataGrid.GridLinesVisibility;
            ResultDataGrid.GridLinesVisibility &= ~DataGridGridLinesVisibility.Vertical;
            ResultDataGrid.FrozenColumnCount = Math.Max(1, _pinnedColumns.Count);
            return;
        }

        if (_virtualGroupingColumnIndex >= 0 && (uint)_virtualGroupingColumnIndex < (uint)ResultDataGrid.Columns.Count)
        {
            // Restore the column to the position the user saw before virtual grouping.
            DataGridColumn labelColumn = ResultDataGrid.Columns[_virtualGroupingColumnIndex];
            labelColumn.DisplayIndex = Math.Min(_virtualGroupingColumnIndex, ResultDataGrid.Columns.Count - 1);
            if (_virtualGroupingColumnMinWidth is { } minWidth)
            {
                labelColumn.MinWidth = minWidth;
            }
        }

        _virtualGroupingColumnMinWidth = null;
        _virtualGroupingColumnIndex = -1;
        if (_gridLinesBeforeVirtualGrouping is { } gridLines)
        {
            ResultDataGrid.GridLinesVisibility = gridLines;
            _gridLinesBeforeVirtualGrouping = null;
        }

        ResultDataGrid.FrozenColumnCount = _pinnedColumns.Count;
    }

    /// <summary>Data column moved to the left edge by flat virtual grouping, or -1.</summary>
    private int _virtualGroupingColumnIndex = -1;

    /// <summary>MinWidth of the label column before flat grouping widened it.</summary>
    private double? _virtualGroupingColumnMinWidth;

    /// <summary>Grid lines to restore when flat virtual grouping ends.</summary>
    private DataGridGridLinesVisibility? _gridLinesBeforeVirtualGrouping;

    /// <summary>
    /// Width the frozen label column needs for the widest group label of the current layout.
    /// Measured with the grid's typeface, then padded for the cell padding, the expander
    /// glyph, the nesting indent and a scrollbar margin.
    /// </summary>
    private double MeasureVirtualGroupLabel(string labelSample)
    {
        const double glyphAndPadding = 58;
        const double deepestIndent = 34;
        const double maxWidth = 520;
        if (labelSample.Length == 0)
        {
            return 220;
        }

        var typeface = new Typeface(
            ResultDataGrid.FontFamily ?? FontFamily.Default,
            ResultDataGrid.FontStyle,
            FontWeight.Bold);
        var formatted = new FormattedText(
            labelSample,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            ResultDataGrid.FontSize > 0 ? ResultDataGrid.FontSize : 12,
            Brushes.Black);
        double width = formatted.WidthIncludingTrailingWhitespace + glyphAndPadding + deepestIndent;
        return Math.Clamp(width, 220, maxWidth);
    }

    void ISqlResultsViewBridge.ResumeGridBinding(bool clearSelection)
    {
        if (ResultDataGrid is null)
        {
            return;
        }

        if (DataContext is SqlResultsViewModel vm)
        {
            var selectedRows = _selectedRowsBeforeBindingSuspension;
            _selectedRowsBeforeBindingSuspension = [];

            // GridItems is the virtual view in flat grouping mode and the normal collection
            // view otherwise; binding GridCollectionView here would silently drop flat grouping
            // after any filter/search pass.
            ResultDataGrid.ItemsSource = vm.GridItems as System.Collections.IEnumerable;
            // ProDataGrid selects row 0 when ItemsSource is reattached, even if
            // there was no selection before. Reapply the prior selection by row
            // identity so sorting/filtering does not select a different first row.
            vm.SelInd = -1;
            if (clearSelection)
            {
                ResultDataGrid.SelectedItems.Clear();
                return;
            }
            if (selectedRows.Length > 0)
            {
                // Use FilteredRows as the visible-row set: DataGridCollectionView
                // enumeration may yield group objects when GroupDescriptions are set.
                HashSet<object> visibleRows;
                var filteredRows = vm.CurrentResultsTable?.FilteredRows;
                if (filteredRows is not null)
                {
                    visibleRows = new HashSet<object>(filteredRows.Cast<object>(), ReferenceEqualityComparer.Instance);
                }
                else
                {
                    visibleRows = vm.GridCollectionView
                        .OfType<TableRow>()
                        .Cast<object>()
                        .ToHashSet(ReferenceEqualityComparer.Instance);
                }

                foreach (var selectedRow in selectedRows)
                {
                    if (selectedRow is not null && visibleRows.Contains(selectedRow))
                    {
                        ResultDataGrid.SelectedItems.Add(selectedRow);
                    }
                }
            }
        }
    }
}
