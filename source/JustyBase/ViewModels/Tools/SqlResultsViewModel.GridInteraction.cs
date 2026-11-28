using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia.Collections;
using Avalonia.Controls.DataGridFiltering;
using JustyBase.Converters;
using JustyBase.Helpers;
using JustyBase.Models;
using JustyBase.Models;
using JustyBase.Services.DataGrid;
using JustyBase.Services.Results;

namespace JustyBase.ViewModels.Tools;

/// <summary>
/// Grid-interaction logic formerly living in <c>SqlResultsView.axaml.cs</c>:
/// grouping, filter-search and selection statistics. The view only translates
/// control events into these calls.
/// </summary>
public sealed partial class SqlResultsViewModel
{
    // ------------------------------------------------------------------
    // Grouping
    // ------------------------------------------------------------------

    /// <summary>
    /// Results at or above this row count have their grouping plan built on a background
    /// thread, so ordering a six-digit result never blocks the dispatcher. Smaller results
    /// are planned inline: the work is a few thousand comparisons and a yield would only
    /// add latency.
    /// </summary>
    internal const int GroupPlanBackgroundRowThreshold = 30_000;

    /// <summary>
    /// Cap on top-level groups materialized by the grid. The collection view creates one group
    /// object per key, and the grid one row-group-info entry per header; at 100k distinct values
    /// that alone dominated the rebuild, even when every group started collapsed. Groupings above
    /// the cap show the first groups and say so in the status line; narrowing the result with a
    /// filter or search brings the rest back.
    /// </summary>
    internal const int GroupLimit = ResultGridGroupPlanBuilder.DefaultGroupLimit;

    /// <summary>
    /// Cap on group headers across all levels, so a low-cardinality outer level cannot open
    /// thousands of nested groups and pay the same cost again on the second level. When the cap
    /// is exceeded the deepest levels are not materialized; top-level groups (statuses) are
    /// always kept, because hiding them looks like lost rows.
    /// </summary>
    internal const int GroupHeaderLimit = ResultGridGroupPlanBuilder.DefaultHeaderLimit;

    private int _groupPlanVersion;
    private Task _groupingCompletion = Task.CompletedTask;
    private List<int>? _requestedGroupColumnIndices;

    /// <summary>
    /// Grouped view from before a text filter was applied. Filtering only removes rows, so the
    /// ordered rows and the already materialized group objects stay valid; clearing the filter
    /// can restore them instead of rebuilding a large grouped grid from scratch.
    /// </summary>
    private readonly record struct UnfilteredGroupedView(
        DataGridCollectionView View,
        ResultGridGroupPlan Plan,
        List<int> Levels,
        TableOfSqlResults Table,
        int RowCount);

    private UnfilteredGroupedView? _unfilteredGroupedView;

    /// <summary>
    /// Flat, TanStack-style grouping layout used when the group tree is too large to materialize.
    /// The grid binds to <see cref="VirtualRows"/> as a plain list: only visible group headers and
    /// expanded leaf rows are present, while counts and paths stay indexed for the whole result.
    /// </summary>
    private ResultGridVirtualGrouping? _virtualGrouping;
    private ResultGridVirtualCollectionView? _virtualView;

    /// <summary>The ItemsSource of the results grid: a normal or a virtual collection view.</summary>
    public object? GridItems => (object?)_virtualView ?? GridCollectionView;

    public bool IsVirtualGrouping => _virtualGrouping is not null;

    /// <summary>Virtual row count exposed for tests and status reporting.</summary>
    public int VirtualRowCount => _virtualGrouping?.TotalRows ?? 0;

    /// <summary>Random access to a virtual row; materializes exactly that row.</summary>
    public object? GetVirtualRow(int index) => _virtualGrouping?.GetAt(index);

    /// <summary>
    /// Rows the summary row aggregates in flat virtual grouping: every visible (filtered) leaf
    /// row, independent of which groups are expanded.
    /// </summary>
    public IReadOnlyList<TableRow> GetVisibleRowsForSummary() => _virtualGrouping?.OrderedRows ?? [];

    /// <summary>Expands or collapses a group in the flat layout (TanStack-style path state).</summary>
    public void ToggleVirtualGroup(string path)
    {
        if (_virtualGrouping is null)
        {
            return;
        }

        double savedOffset = ViewBridge?.GetGridVerticalOffset() ?? 0;
        _virtualGrouping.Toggle(path);
        _virtualView?.Refresh();
        RowsLoadingMessage = $"{_virtualGrouping.LeafCount:N0} rows · {_virtualGrouping.GroupCount:N0} groups · " +
            $"{_virtualGrouping.TotalRows:N0} visible · {_virtualGrouping.ExpandedPaths.Count:N0} expanded";
        ViewBridge?.RecalculateSummaryValues();
        ViewBridge?.RestoreGridVerticalOffset(savedOffset);
    }

    /// <summary>
    /// Re-renders the virtual group headers after the summary configuration changed: group rows
    /// carry aggregated values in their cells, so a new sum/count/average has to invalidate the
    /// virtual layout and let the grid re-create the visible group rows.
    /// </summary>
    private void RefreshVirtualGroupSummaries()
    {
        if (_virtualGrouping is null || CurrentResultsTable is null)
        {
            return;
        }

        _virtualGrouping.SetSummaries(CurrentResultsTable, ColumnSummaries);
        _virtualView?.Refresh();
    }

    /// <summary>
    /// Drops the cached unfiltered grouped view and, unless <paramref name="keepLiveView"/> is
    /// set, also the flat grouping layout the grid is showing.
    /// </summary>
    /// <param name="keepLiveView">Keep the current flat grouping and its presentation on screen.
    /// A rebuild that stays in the flat layout (e.g. sorting a grouped result) must not release
    /// the grouping mode first: releasing it moves the label column back to its original
    /// position for the duration of the plan, which reads as the grouping column jumping away
    /// and returning on every sort.</param>
    private void DropUnfilteredGroupedView(bool keepLiveView = false)
    {
        if (_virtualGrouping is not null)
        {
            if (keepLiveView)
            {
                _unfilteredGroupedView = null;
                return;
            }

            // Leave no selection/scroll state pointing into a row list that is being replaced.
            SelInd = -1;
            ViewBridge?.SetVirtualGroupingMode(false);
        }

        _unfilteredGroupedView = null;
        _virtualGrouping = null;
        _virtualView = null;
    }

    /// <summary>
    /// Completes when the pending background grouping plan was applied (or abandoned).
    /// Public grouping entry points stay synchronous for small results; tests that group a
    /// large result await this instead of pumping the dispatcher.
    /// </summary>
    internal Task GroupingCompletion => _groupingCompletion;

    /// <summary>Most recently applied grouping plan, or null when ungrouped.</summary>
    internal ResultGridGroupPlan? LastGroupPlan { get; private set; }

    /// <summary>
    /// Drops any in-flight background grouping plan. Called whenever the rows or the view are
    /// replaced by something the plan no longer describes (filter, sort, ungroup, new result),
    /// so a slow plan can never overwrite a newer state.
    /// </summary>
    private void InvalidatePendingGroupPlan() => _groupPlanVersion++;

    /// <summary>
    /// Grouping levels the grid is showing or is about to show. While a large plan is being
    /// built the grid still holds the previous view, so the pending levels (not the view's
    /// descriptions) are what a second toggle or a reorder has to build on.
    /// </summary>
    private List<int> GetActiveGroupColumnIndices()
        => _requestedGroupColumnIndices ?? ResolveGroupedColumnIndices(GridCollectionView);

    /// <summary>
    /// Adds or removes a grouping level for <paramref name="columnName"/> and refreshes
    /// the grouped-columns state plus the summary row.
    /// </summary>
    public void ToggleGroupByColumn(string columnName, IResultGridGroupingService groupingService)
    {
        if (GridCollectionView is null || CurrentResultsTable is null)
        {
            return;
        }

        // Grouping walks every item, so a paged spill cannot be grouped in
        // place. Materialize the filtered result when the shared budget allows
        // it; otherwise refuse instead of silently grouping one page.
        if (IsSpillMode)
        {
            _ = ToggleGroupByColumnSpillAsync(columnName, groupingService);
            return;
        }

        ApplyToggleGroupByColumn(columnName, groupingService);
    }

    private async Task ToggleGroupByColumnSpillAsync(string columnName, IResultGridGroupingService groupingService)
    {
        try
        {
            if (!await TryMaterializeSpillForGroupingAsync())
            {
                return;
            }

            ApplyToggleGroupByColumn(columnName, groupingService);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            _messageForUserTools.ShowSimpleMessageBoxInstance($"Could not group spilled result: {ex.Message}");
        }
    }

    private void ApplyToggleGroupByColumn(string columnName, IResultGridGroupingService groupingService)
    {
        if (GridCollectionView is null || CurrentResultsTable is null)
        {
            return;
        }

        // The guard has to look at the rows, not at the view: a windowed grouped view only
        // reports the rows of the groups it materialized.
        if (CurrentResultsTable.FilteredRows.Count >= 1_000_000)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance("Too many items to group");
            return;
        }

        var groupedPropertyNames = GetActiveGroupColumnIndices()
            .Select(static columnIndex => GroupPropertyNameHelper.CreatePropertyName(columnIndex))
            .ToList();
        var togglePlan = groupingService.BuildTogglePlan(columnName, CurrentResultsTable.Headers, groupedPropertyNames);
        if (togglePlan.Action == GroupingToggleAction.None)
        {
            return;
        }

        List<int> groupColumnIndices = BuildGroupedColumnIndices(togglePlan);
        RefreshGroupedColumnsState(groupColumnIndices);
        RebuildGroupedView(groupColumnIndices);

        // Post to dispatcher so the DataGrid layout updates first (headers shifting).
        Dispatcher.UIThread.Post(
            () => ViewBridge?.RecalculateSummaryValues(),
            DispatcherPriority.Input);
    }

    /// <summary>
    /// Column indexes for the grouping levels after the pending toggle, in level order.
    /// </summary>
    private List<int> BuildGroupedColumnIndices(GroupingTogglePlan togglePlan)
    {
        List<int> current = GetActiveGroupColumnIndices();
        var result = new List<int>(current.Count + 1);
        for (int i = 0; i < current.Count; i++)
        {
            if (togglePlan.Action == GroupingToggleAction.Remove && i == togglePlan.ExistingIndex)
            {
                continue;
            }

            result.Add(current[i]);
        }

        if (togglePlan.Action == GroupingToggleAction.Add)
        {
            int addedIndex = ResultGridGroupingFactory.ResolveColumnIndex(togglePlan.PropertyName);
            if (addedIndex >= 0)
            {
                result.Add(addedIndex);
            }
        }

        return result;
    }

    /// <summary>
    /// Asks for a grouped view over the current filtered rows. The plan orders the rows by the
    /// grouping keys (so the collection view can use its <c>LastIndex</c> fast path and never
    /// emits two headers for one key) and bounds how many groups the grid materializes. See
    /// <see cref="RequestGroupedView"/>.
    /// </summary>
    private void RebuildGroupedView(List<int> groupColumnIndices)
        => RequestGroupedView(groupColumnIndices, reorderFilteredRows: false, allowBackground: true);

    /// <summary>
    /// Builds the grouping plan for <paramref name="groupColumnIndices"/> and swaps the grid
    /// view over to it. Large results are planned on a background thread: the grid keeps its
    /// current view (and stays responsive) until the plan is ready.
    /// </summary>
    /// <param name="groupColumnIndices">Levels to group by, outermost first; empty ungroups.</param>
    /// <param name="reorderFilteredRows">True when the plan's row order is also the sort the
    /// user asked for, so <see cref="TableOfSqlResults.FilteredRows"/> must follow it.</param>
    /// <param name="allowBackground">False forces inline planning, e.g. from inside a filter
    /// pass that already owns the grid binding.</param>
    private void RequestGroupedView(
        List<int> groupColumnIndices,
        bool reorderFilteredRows,
        bool allowBackground)
    {
        if (CurrentResultsTable is null)
        {
            return;
        }

        // Flat mode keeps every group object out of the collection view. The threshold is above
        // normal category/status groupings but far below the point where the grid's group tree
        // and slot table started to dominate every interaction.
        bool wantsFlatLayout = CurrentResultsTable.FilteredRows.Count >= 100_000;

        // A rebuild that stays in the flat layout keeps the grouping mode itself on screen; only
        // leaving flat mode releases it. Releasing it here moved the label column back to its
        // original position and restored vertical grid lines until the new plan arrived, so a
        // sort of a grouped result made the grouping column jump away and back.
        DropUnfilteredGroupedView(keepLiveView: wantsFlatLayout && groupColumnIndices.Count > 0);

        if (groupColumnIndices.Count == 0)
        {
            _virtualGrouping = null;
            ApplyUngroupedView();
            return;
        }

        (int headerSortColumn, ListSortDirection headerSortDirection) = GetHeaderSort();

        if (wantsFlatLayout)
        {
            RequestVirtualGrouping(snapshot: null, groupColumnIndices, headerSortColumn, headerSortDirection, reorderFilteredRows);
            return;
        }

        _virtualGrouping = null;
        (int sortColumn, ListSortDirection sortDirection) = (headerSortColumn, headerSortDirection);
        List<TableRow> snapshot = CurrentResultsTable.FilteredRows.ToList();

        // Any plan still in flight describes the previous state; drop it before this request
        // either applies inline or starts its own background plan.
        InvalidatePendingGroupPlan();
        _requestedGroupColumnIndices = groupColumnIndices;

        if (!allowBackground || snapshot.Count < GroupPlanBackgroundRowThreshold)
        {
            ResultGridGroupPlan plan = ResultGridGroupPlanBuilder.Build(
                snapshot,
                groupColumnIndices,
                sortColumn,
                sortDirection,
                GroupLimit, GroupHeaderLimit);
            ApplyGroupPlanWithBinding(plan, reorderFilteredRows);
            return;
        }

        _ = BuildAndApplyGroupPlanAsync(
            snapshot,
            groupColumnIndices,
            sortColumn,
            sortDirection,
            reorderFilteredRows);
    }

    /// <summary>
    /// Plans a large grouping off the UI thread, then applies it on the dispatcher. Only the
    /// newest request wins: a plan superseded by a later toggle/sort/filter is dropped.
    /// </summary>
    private async Task BuildAndApplyGroupPlanAsync(
        List<TableRow> snapshot,
        List<int> groupColumnIndices,
        int sortColumn,
        ListSortDirection sortDirection,
        bool reorderFilteredRows)
    {
        int version = ++_groupPlanVersion;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _groupingCompletion = completion.Task;
        RowsLoadingMessage = reorderFilteredRows
            ? $"Sorting {snapshot.Count:N0} rows…"
            : $"Grouping {snapshot.Count:N0} rows…";

        try
        {
            ResultGridGroupPlan plan = await Task
                .Run(() => ResultGridGroupPlanBuilder.Build(
                    snapshot,
                    groupColumnIndices,
                    sortColumn,
                    sortDirection,
                    GroupLimit, GroupHeaderLimit))
                .ConfigureAwait(true);

            if (version != _groupPlanVersion || CurrentResultsTable is null)
            {
                return;
            }

            await UiThreadMarshal
                .InvokeAsync(() => ApplyGroupPlanWithBinding(plan, reorderFilteredRows))
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            RowsLoadingMessage = $"Could not group: {ex.Message}";
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    /// <summary>
    /// Builds the flat grouping layout from an ordered snapshot on a background thread, then binds
    /// the grid to the small visible sequence instead of a full collection-view group tree.
    /// </summary>
    /// <param name="sortColumn">Innermost sort column (a header sort that is not a grouping
    /// level), or -1 for grouping order only.</param>
    /// <param name="sortDirection">Direction of <paramref name="sortColumn"/>.</param>
    /// <param name="reorderFilteredRows">True for a header sort: the table's row order must
    /// follow the sorted view, just as it does in the native grouped mode.</param>
    private void RequestVirtualGrouping(
        List<TableRow>? snapshot,
        List<int> groupColumnIndices,
        int sortColumn,
        ListSortDirection sortDirection,
        bool reorderFilteredRows)
    {
        // The view has no GroupDescriptions in flat mode, so the requested levels are the only
        // source of truth for a later toggle or reorder.
        _requestedGroupColumnIndices = groupColumnIndices;
        int version = ++_groupPlanVersion;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _groupingCompletion = completion.Task;
        RowsLoadingMessage = sortColumn >= 0
            ? $"Sorting {CurrentResultsTable!.FilteredRows.Count:N0} rows…"
            : $"Grouping {CurrentResultsTable!.FilteredRows.Count:N0} rows…";
        snapshot ??= CurrentResultsTable.FilteredRows.ToList();

        // Rebuilding (a sort, a regroup, a filter reset) must not fold the tree back up: the
        // expanded paths describe what the user opened and stay valid as long as the group keys
        // still exist in the new layout.
        string[] expandedPaths = _virtualGrouping is null
            ? []
            : [.. _virtualGrouping.ExpandedPaths];
        double savedOffset = ViewBridge?.GetGridVerticalOffset() ?? 0;

        _ = BuildVirtualGroupingAsync(
            snapshot,
            groupColumnIndices,
            sortColumn,
            sortDirection,
            reorderFilteredRows,
            expandedPaths,
            savedOffset,
            version,
            completion);
    }

    private async Task BuildVirtualGroupingAsync(
        List<TableRow> snapshot,
        List<int> groupColumnIndices,
        int sortColumn,
        ListSortDirection sortDirection,
        bool reorderFilteredRows,
        string[] expandedPaths,
        double savedOffset,
        int version,
        TaskCompletionSource completion)
    {
        try
        {
            ResultGridVirtualGrouping grouping = await Task.Run(() =>
            {
                List<TableRow> ordered = ResultGridGroupPlanBuilder.OrderRows(
                    snapshot, groupColumnIndices, sortColumn, sortDirection);
                var result = new ResultGridVirtualGrouping(groupColumnIndices);
                result.SetRows(ordered);
                // Same group keys describe the same groups, so reopening what the user had
                // expanded keeps the sort from folding the tree back up.
                result.RestoreExpandedPaths(expandedPaths);
                return result;
            }).ConfigureAwait(true);

            if (version != _groupPlanVersion || CurrentResultsTable is null)
            {
                return;
            }

            await UiThreadMarshal.InvokeAsync(() =>
            {
                if (reorderFilteredRows)
                {
                    // A header sort owns the table order too (export, find, row-index lookups),
                    // the same way the native grouped path follows its plan's row order.
                    CurrentResultsTable.FilteredRows.ReplaceAll([.. grouping.OrderedRows]);
                    CurrentResultsTable.RebuildRowIndexMap();
                }

                _virtualGrouping = grouping;
                LastGroupPlan = null;
                // Group labels read NAME = VALUE (count), so the index needs the headers.
                grouping.SetColumnHeaders(CurrentResultsTable.Headers);
                // Column aggregates (sums, counts, ...) are rendered inside group headers in
                // flat mode; the native mode gets them from DataGridCollectionViewGroup.
                grouping.SetSummaries(CurrentResultsTable, ColumnSummaries);

                // Swap the index behind the view the grid is already bound to. A new view object
                // would force a detach/rebind, which is what made the grouping column jump on
                // every sort of a grouped result.
                if (_virtualView is { } liveView)
                {
                    liveView.ReplaceGrouping(grouping);
                }
                else
                {
                    _virtualView = new ResultGridVirtualCollectionView(grouping);
                    OnPropertyChanged(nameof(GridItems));
                }

                SelInd = -1;
                ViewBridge?.SetVirtualGroupingMode(true, grouping.FirstLevelColumnIndex, grouping.LongestLabel);
                OnPropertyChanged(nameof(IsVirtualGrouping));
                RowsLoadingMessage = $"{grouping.LeafCount:N0} rows · {grouping.GroupCount:N0} groups";
                ViewBridge?.RecalculateSummaryValues();
                // The same view instance was reset, so the previous offset still describes the
                // same first row.
                ViewBridge?.RestoreGridVerticalOffset(savedOffset);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            RowsLoadingMessage = $"Could not group: {ex.Message}";
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    /// <summary>Applies a plan while owning the grid binding (detach, swap, reattach).</summary>
    private void ApplyGroupPlanWithBinding(ResultGridGroupPlan plan, bool reorderFilteredRows)
    {
        ViewBridge?.SuspendGridBinding();
        try
        {
            ApplyGroupPlan(plan, reorderFilteredRows);
        }
        finally
        {
            ViewBridge?.ResumeGridBinding(clearSelection: false);
        }
    }

    /// <summary>
    /// Replaces the grid's view with one built from <paramref name="plan"/>. The caller owns
    /// the grid binding.
    /// </summary>
    private void ApplyGroupPlan(ResultGridGroupPlan plan, bool reorderFilteredRows)
    {
        if (CurrentResultsTable is null)
        {
            return;
        }

        if (reorderFilteredRows)
        {
            // Sorting inside the groups is the sort the user asked for, so the table follows
            // the same order (export, find, row index lookups). The view still gets only the
            // windowed rows below, so windowing never drops rows from the table.
            CurrentResultsTable.FilteredRows.ReplaceAll(plan.Rows);
            CurrentResultsTable.RebuildRowIndexMap();
        }

        DataGridCollectionView view = new(
            plan.ViewRows,
            isDataSorted: true,
            isDataInGroupOrder: true);

        using (view.DeferRefresh())
        {
            foreach (int columnIndex in plan.GroupColumnIndices)
            {
                DataGridGroupDescription? group =
                    ResultGridGroupingFactory.CreateGroupDescription(CurrentResultsTable, columnIndex);
                if (group is not null)
                {
                    view.GroupDescriptions.Add(group);
                }
            }
        }

        // Assign the view first: the setter clears LastGroupPlan because a view assigned from
        // outside this pipeline belongs to a different state.
        GridCollectionView = view;
        LastGroupPlan = plan;

        // The requested levels stay in _requestedGroupColumnIndices even when the plan could not
        // materialize the deepest one: the grouping bar keeps showing what the user asked for,
        // and a later reorder/filter can make the level fit.
        RowsLoadingMessage = BuildGroupingStatusMessage(plan);
    }

    /// <summary>
    /// Restores the ungrouped view. The rows were ordered for grouping, so the last header
    /// sort is applied again before showing them.
    /// </summary>
    private void ApplyUngroupedView()
    {
        if (CurrentResultsTable is null)
        {
            return;
        }

        LastGroupPlan = null;
        _requestedGroupColumnIndices = null;
        DropUnfilteredGroupedView();
        InvalidatePendingGroupPlan();
        ViewBridge?.SuspendGridBinding();
        try
        {
            if (CurrentResultsTable.ColumnsToSort.Count > 0)
            {
                CurrentResultsTable.SortFilteredRows();
            }

            GridCollectionView = new DataGridCollectionView(CurrentResultsTable.FilteredRows);
            RowsLoadingMessage = $"{CurrentResultsTable.FilteredRows.Count:N0} rows";
        }
        finally
        {
            ViewBridge?.ResumeGridBinding(clearSelection: false);
        }
    }

    /// <summary>Sort column and direction requested by the last header click, or -1.</summary>
    private (int SortColumn, ListSortDirection SortDirection) GetHeaderSort()
    {
        if (CurrentResultsTable is null || CurrentResultsTable.ColumnsToSort.Count == 0)
        {
            return (-1, ListSortDirection.Ascending);
        }

        TableOfSqlResults.SortInfo headerSort = CurrentResultsTable.ColumnsToSort[0];
        return (headerSort.ColNumber, headerSort.SortDirection);
    }

    private string BuildGroupingStatusMessage(ResultGridGroupPlan plan)
    {
        string rows = $"{plan.Rows.Count:N0} rows";
        string groups = $"{plan.TotalGroupCount:N0} groups";
        string message = plan.IsWindowed
            ? $"{rows} · {groups} · showing first {plan.VisibleGroupCount:N0}"
            : $"{rows} · {groups}";

        if (!plan.HasDroppedLevels || CurrentResultsTable is null)
        {
            return message;
        }

        var dropped = new List<string>();
        for (int i = plan.GroupColumnIndices.Count; i < plan.RequestedGroupColumnIndices.Count; i++)
        {
            int columnIndex = plan.RequestedGroupColumnIndices[i];
            if ((uint)columnIndex < (uint)CurrentResultsTable.Headers.Count)
            {
                dropped.Add(CurrentResultsTable.Headers[columnIndex]);
            }
        }

        return dropped.Count == 0
            ? message
            : $"{message} · {string.Join(", ", dropped)} not grouped (too many groups)";
    }

    /// <summary>Column indexes currently used as grouping levels, in level order.</summary>
    private static List<int> ResolveGroupedColumnIndices(DataGridCollectionView? view)
    {
        if (view is null)
        {
            return [];
        }

        List<int> result = new(view.GroupDescriptions.Count);
        foreach (DataGridGroupDescription description in view.GroupDescriptions)
        {
            int columnIndex = description is ResultGridGroupDescription resultDescription
                ? resultDescription.ColumnIndex
                : ResultGridGroupingFactory.ResolveColumnIndex(description.PropertyName);
            if (columnIndex >= 0)
            {
                result.Add(columnIndex);
            }
        }

        return result;
    }

    /// <summary>
    /// Reorders an existing grouping level. Called from the grouped-column reorder behavior.
    /// </summary>
    public void MoveGroup(string sourceColName, string targetColName, IResultGridGroupingService groupingService)
    {
        if (GridCollectionView is null || CurrentResultsTable is null)
        {
            return;
        }

        List<int> groupColumnIndices = GetActiveGroupColumnIndices();
        var groupedPropertyNames = groupColumnIndices
            .Select(static columnIndex => GroupPropertyNameHelper.CreatePropertyName(columnIndex))
            .ToList();
        if (!groupingService.TryFindMoveIndexes(
                groupedPropertyNames,
                CurrentResultsTable.Headers,
                sourceColName,
                targetColName,
                out int sourceIndex,
                out int targetIndex))
        {
            return;
        }

        if ((uint)sourceIndex >= (uint)groupColumnIndices.Count)
        {
            return;
        }

        groupColumnIndices = [.. groupColumnIndices];
        int moved = groupColumnIndices[sourceIndex];
        groupColumnIndices.RemoveAt(sourceIndex);
        groupColumnIndices.Insert(Math.Clamp(targetIndex, 0, groupColumnIndices.Count), moved);

        RefreshGroupedColumnsState(groupColumnIndices);
        RebuildGroupedView(groupColumnIndices);

        Dispatcher.UIThread.Post(
            () => ViewBridge?.RecalculateSummaryValues(),
            DispatcherPriority.Input);
    }

    /// <summary>
    /// Shows the requested grouping levels in the grouping bar. Used instead of reading the
    /// view while a background plan is pending: the view still belongs to the previous
    /// grouping, so the bar would show the old levels until the plan lands.
    /// </summary>
    private void RefreshGroupedColumnsState(IReadOnlyList<int> groupColumnIndices)
    {
        GroupedColumns.Clear();
        if (CurrentResultsTable is null)
        {
            return;
        }

        foreach (int columnIndex in groupColumnIndices)
        {
            if ((uint)columnIndex < (uint)CurrentResultsTable.Headers.Count)
            {
                GroupedColumns.Add(CurrentResultsTable.Headers[columnIndex]);
            }
        }
    }

    // ------------------------------------------------------------------
    // Filter / search
    // ------------------------------------------------------------------

    /// <summary>
    /// Applies the row filter for the current <see cref="SearchText"/>/<see cref="ContainsGeneralSearch"/>
    /// and rebuilds the collection view. Scheduled from the view's debounce timer.
    /// </summary>
    public void ApplyFilterSearch(IResultGridSearchService searchService)
    {
        if (CurrentResultsTable is null || CurrentResultsTable.Headers.Count <= 0)
        {
            return;
        }

        if (IsSpillMode)
        {
            _ = ApplySpillFilterAsync();
            return;
        }

        if (SearchInProgress || CurrentResultsTable.Rows is null || CurrentResultsTable.Rows.Count <= 0)
        {
            return;
        }

        List<int> groupColumnIndices = GetActiveGroupColumnIndices();
        bool hasTextFilter = !string.IsNullOrWhiteSpace(SearchText);

        if (_virtualGrouping is not null)
        {
            ApplyVirtualFilter(searchService);
            return;
        }

        // Clearing the text filter restores the exact grouped view that was bound before it.
        // Rebuilding a grouped view over a large result is the expensive part of a filter pass;
        // its rows and group objects are still valid because filtering only removes rows.
        if (!hasTextFilter &&
            TryGetUnfilteredGroupedView(groupColumnIndices, out DataGridCollectionView? cachedView, out ResultGridGroupPlan? cachedPlan))
        {
            RestoreUnfilteredGroupedView(searchService, cachedView!, cachedPlan!);
            return;
        }

        SearchInProgress = true;
        // Capture before SuspendGridBinding detaches ItemsSource (which clears selection).
        bool clearLargeSelection = SelectedItems?.Count > 5_000;
        _requestedGroupColumnIndices = groupColumnIndices;
        InvalidatePendingGroupPlan();

        if (hasTextFilter && groupColumnIndices.Count > 0 && _unfilteredGroupedView is null &&
            GridCollectionView is not null && LastGroupPlan is not null)
        {
            _unfilteredGroupedView = new UnfilteredGroupedView(
                GridCollectionView,
                LastGroupPlan,
                [.. groupColumnIndices],
                CurrentResultsTable,
                CurrentResultsTable.Rows.Count);
        }

        try
        {
            // Detach so FilteredRows mutations do not layout against a live DataGrid.
            ViewBridge?.SuspendGridBinding();

            searchService.ApplySearch(CurrentResultsTable, SearchText, null, ContainsGeneralSearch);

            if (clearLargeSelection && SelectedItems is not null && SelectedItems.Count > 0)
            {
                SelectedItems.Clear();
            }

            // A new view is created for the filtered rows, so the grouping levels (which live
            // on the old view) have to be rebuilt; otherwise searching silently ungrouped the
            // result while the grouped-column list still showed the columns. The rebuild stays
            // inline: this pass already owns the grid binding.
            if (groupColumnIndices.Count > 0)
            {
                ResultGridGroupPlan plan = BuildFilteredGroupPlan(groupColumnIndices);
                ApplyGroupPlan(plan, reorderFilteredRows: false);
            }
            else
            {
                LastGroupPlan = null;
                _requestedGroupColumnIndices = null;
                GridCollectionView = new DataGridCollectionView(CurrentResultsTable.FilteredRows);
                RowsLoadingMessage = $"{GridCollectionView.Count:N0} rows";
            }

            ViewBridge?.RecalculateSummaryValues();
            RefreshFind();
            ViewBridge?.InvalidateSummaryLayout();
        }
        finally
        {
            ViewBridge?.ResumeGridBinding(clearSelection: clearLargeSelection);
            SearchInProgress = false;
        }
    }

    /// <summary>
    /// Filters a virtual grouped result by re-indexing its already ordered rows. Only the matching
    /// rows are kept; the group index and expansion state survive, and the grid sees a Reset.
    /// </summary>
    private void ApplyVirtualFilter(IResultGridSearchService searchService)
    {
        SearchInProgress = true;
        try
        {
            ViewBridge?.SuspendGridBinding();
            searchService.ApplySearch(CurrentResultsTable!, SearchText, null, ContainsGeneralSearch);

            var visible = new HashSet<TableRow>(CurrentResultsTable!.FilteredRows, ReferenceEqualityComparer.Instance);
            _virtualGrouping!.FilterTo(visible);
            _virtualView?.Refresh();
            RowsLoadingMessage = $"{_virtualGrouping.LeafCount:N0} rows · {_virtualGrouping.GroupCount:N0} groups · " +
                $"{_virtualGrouping.TotalRows:N0} visible";
            ViewBridge?.RecalculateSummaryValues();
            RefreshFind();
            ViewBridge?.InvalidateSummaryLayout();
        }
        finally
        {
            ViewBridge?.ResumeGridBinding(clearSelection: false);
            SearchInProgress = false;
        }
    }

    /// <summary>
    /// True when the grouped view cached before filtering still describes the current result and
    /// grouping levels. Grouping, sorting, new results and cleanup drop the cache.
    /// </summary>
    private bool TryGetUnfilteredGroupedView(
        IReadOnlyList<int> levels,
        out DataGridCollectionView? view,
        out ResultGridGroupPlan? plan)
    {
        view = null;
        plan = null;
        if (_unfilteredGroupedView is not { } snapshot ||
            CurrentResultsTable is null ||
            !ReferenceEquals(snapshot.Table, CurrentResultsTable) ||
            snapshot.RowCount != CurrentResultsTable.Rows.Count ||
            snapshot.Levels.Count != levels.Count)
        {
            return false;
        }

        for (int i = 0; i < levels.Count; i++)
        {
            if (snapshot.Levels[i] != levels[i])
            {
                return false;
            }
        }

        view = snapshot.View;
        plan = snapshot.Plan;
        return true;
    }

    /// <summary>
    /// Restores the pre-filter view with a direct ItemsSource swap: the grid keeps its existing
    /// group objects instead of rebuilding them for a result it already displayed.
    /// </summary>
    private void RestoreUnfilteredGroupedView(
        IResultGridSearchService searchService,
        DataGridCollectionView view,
        ResultGridGroupPlan plan)
    {
        SearchInProgress = true;
        try
        {
            // Restore FilteredRows first; the cached view's source is a separate row snapshot,
            // so this does not notify the grid while it is still bound to the filtered view.
            searchService.ApplySearch(CurrentResultsTable!, string.Empty, null, ContainsGeneralSearch);

            ViewBridge?.PrepareGridBindingSwap();
            GridCollectionView = view;
            LastGroupPlan = plan;
            RowsLoadingMessage = BuildGroupingStatusMessage(plan);
            ViewBridge?.ResumeGridBinding(clearSelection: false);

            ViewBridge?.RecalculateSummaryValues();
            RefreshFind();
            ViewBridge?.InvalidateSummaryLayout();
        }
        finally
        {
            SearchInProgress = false;
        }
    }

    /// <summary>
    /// Builds the plan for a filtered grouped result. The cached plan's rows are already ordered
    /// by the grouping keys; filtering preserves that order, so only the group boundaries need
    /// rescanning instead of sorting every row again.
    /// </summary>
    private ResultGridGroupPlan BuildFilteredGroupPlan(List<int> groupColumnIndices)
    {
        if (_unfilteredGroupedView is { } snapshot &&
            ReferenceEquals(snapshot.Table, CurrentResultsTable))
        {
            var visible = new HashSet<TableRow>(CurrentResultsTable!.FilteredRows, ReferenceEqualityComparer.Instance);
            List<TableRow> ordered = snapshot.Plan.Rows.Where(visible.Contains).ToList();
            return ResultGridGroupPlanBuilder.BuildFromOrderedRows(
                ordered, groupColumnIndices, GroupLimit, GroupHeaderLimit);
        }

        (int sortColumn, ListSortDirection sortDirection) = GetHeaderSort();
        return ResultGridGroupPlanBuilder.Build(
            CurrentResultsTable!.FilteredRows,
            groupColumnIndices,
            sortColumn,
            sortDirection,
            GroupLimit, GroupHeaderLimit);
    }

    /// <summary>
    /// Re-applies the grid's column filters to the spilled result in SQLite.
    /// Called by the view when <see cref="FilteringModel"/> changes; without this,
    /// a column filter would only hide rows on the currently visible page.
    /// </summary>
    public void ApplySpillColumnFiltering()
    {
        if (!IsSpillMode || _spillStore is null || _applyingSpillFilter)
        {
            return;
        }

        _ = ApplySpillFilterAsync();
    }

    /// <summary>
    /// Runs the grid search and the column filters against the spilled result in
    /// SQLite, then loads the first matching page. The COUNT(*) and page query run
    /// off the UI thread; spill operations are serialized so each user action
    /// applies in order, and disposing the store invalidates pending pages.
    /// </summary>
    private async Task ApplySpillFilterAsync()
    {
        ResultSpillStore? store = _spillStore;
        if (store is null)
        {
            return;
        }

        SpillFilter filter = BuildSpillFilter();
        string signature = BuildSpillFilterSignature(filter);
        if (string.Equals(signature, _appliedSpillFilterSignature, StringComparison.Ordinal))
        {
            return;
        }

        IReadOnlyList<SpillSortKey> sort = _spillSort;
        int pageSize = SpillPageSize;
        bool clearLargeSelection = SelectedItems?.Count > 5_000;

        SearchInProgress = true;
        try
        {
            using (await _spillOperationGate.LockAsync())
            {
                int version = Interlocked.Increment(ref _spillOperationVersion);
                if (!ReferenceEquals(store, _spillStore))
                {
                    return;
                }

                (int filtered, IReadOnlyList<object?[]> page) = await Task.Run(() =>
                {
                    int count = store.SetFilter(filter);
                    return (count, store.ReadPage(0, pageSize, sort));
                });

                if (version != Volatile.Read(ref _spillOperationVersion) || !ReferenceEquals(store, _spillStore))
                {
                    return;
                }

                _applyingSpillFilter = true;
                ViewBridge?.SuspendGridBinding();
                try
                {
                    _spillFilter = filter;
                    _appliedSpillFilterSignature = signature;
                    SpillFilteredRows = filtered;
                    ApplySpillPageRows(page, 0);

                    if (clearLargeSelection && SelectedItems is not null && SelectedItems.Count > 0)
                    {
                        SelectedItems.Clear();
                    }

                    GridCollectionView = new DataGridCollectionView(CurrentResultsTable.FilteredRows);
                    RowsLoadingMessage = BuildSpillStatusMessage();
                    ViewBridge?.RecalculateSummaryValues();
                    RefreshFind();
                    ViewBridge?.InvalidateSummaryLayout();
                }
                finally
                {
                    ViewBridge?.ResumeGridBinding(clearSelection: clearLargeSelection);
                    _applyingSpillFilter = false;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            RowsLoadingMessage = $"Filter failed: {ex.Message}";
        }
        finally
        {
            SearchInProgress = false;
            NotifySpillCommands();
        }
    }

    private static string BuildSpillFilterSignature(SpillFilter filter)
    {
        var signature = new StringBuilder();
        signature.Append(filter.ContainsSearch ? '1' : '0')
            .Append('|')
            .Append(filter.SearchText ?? string.Empty);

        foreach (SpillColumnFilter column in filter.ColumnFilters)
        {
            signature.Append('|')
                .Append(column.ColumnIndex)
                .Append(',')
                .Append((int)column.Operator)
                .Append(',')
                .Append(column.IncludeNull ? '1' : '0')
                .Append(',')
                .Append(column.Value?.ToString() ?? "\u0000");

            if (column.Values is not null)
            {
                foreach (object? value in column.Values)
                {
                    signature.Append(',').Append(value?.ToString() ?? "\u0000");
                }
            }
        }

        return signature.ToString();
    }

    private SpillFilter BuildSpillFilter()
    {
        var columnFilters = new List<SpillColumnFilter>();
        foreach (FilteringDescriptor descriptor in FilteringModel.Descriptors)
        {
            int index = ResolveSpillColumnIndex(descriptor);
            if (index < 0)
            {
                continue;
            }

            switch (descriptor.Operator)
            {
                case FilteringOperator.Equals:
                    columnFilters.Add(descriptor.Value is null
                        ? new SpillColumnFilter(index, SpillFilterOperator.IsNull)
                        : new SpillColumnFilter(index, SpillFilterOperator.Equal, descriptor.Value));
                    break;
                case FilteringOperator.NotEquals:
                    columnFilters.Add(descriptor.Value is null
                        ? new SpillColumnFilter(index, SpillFilterOperator.IsNotNull)
                        : new SpillColumnFilter(index, SpillFilterOperator.NotEqual, descriptor.Value));
                    break;
                case FilteringOperator.Contains:
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.Contains, descriptor.Value));
                    break;
                case FilteringOperator.StartsWith:
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.StartsWith, descriptor.Value));
                    break;
                case FilteringOperator.EndsWith:
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.EndsWith, descriptor.Value));
                    break;
                case FilteringOperator.GreaterThan:
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.GreaterThan, descriptor.Value));
                    break;
                case FilteringOperator.GreaterThanOrEqual:
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.GreaterThanOrEqual, descriptor.Value));
                    break;
                case FilteringOperator.LessThan:
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.LessThan, descriptor.Value));
                    break;
                case FilteringOperator.LessThanOrEqual:
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.LessThanOrEqual, descriptor.Value));
                    break;
                case FilteringOperator.Between when descriptor.Values is { Count: >= 2 }:
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.GreaterThanOrEqual, descriptor.Values[0]));
                    columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.LessThanOrEqual, descriptor.Values[1]));
                    break;
                case FilteringOperator.In when descriptor.Values is { Count: > 0 }:
                    bool includeNull = descriptor.Values.Any(static value => value is null);
                    object[] values = descriptor.Values.Where(static value => value is not null).ToArray();
                    if (values.Length == 0)
                    {
                        columnFilters.Add(new SpillColumnFilter(index, SpillFilterOperator.IsNull));
                    }
                    else
                    {
                        columnFilters.Add(new SpillColumnFilter(
                            index,
                            SpillFilterOperator.In,
                            Values: values,
                            IncludeNull: includeNull));
                    }

                    break;
            }
        }

        return new SpillFilter(
            string.IsNullOrWhiteSpace(SearchText) ? null : SearchText,
            ContainsGeneralSearch,
            columnFilters);
    }

    private int ResolveSpillColumnIndex(FilteringDescriptor descriptor)
    {
        const string prefix = "Fields[";
        string? path = descriptor.PropertyPath;
        if (path is not null)
        {
            int start = path.IndexOf(prefix, StringComparison.Ordinal);
            if (start >= 0)
            {
                int end = path.IndexOf(']', start + prefix.Length);
                if (end > start
                    && int.TryParse(
                        path.AsSpan(start + prefix.Length, end - start - prefix.Length),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int index)
                    && index >= 0
                    && index < CurrentResultsTable.Headers.Count)
                {
                    return index;
                }
            }
        }

        if (descriptor.ColumnId is string columnId)
        {
            int index = CurrentResultsTable.Headers.IndexOf(columnId);
            if (index >= 0)
            {
                return index;
            }
        }

        return -1;
    }

    // ------------------------------------------------------------------
    // Sorting
    // ------------------------------------------------------------------

    /// <summary>
    /// Applies a single-column custom sort to the underlying table and rebuilds the view.
    /// The DataGrid column visuals (sort glyphs) stay in the view.
    /// </summary>
    /// <remarks>
    /// When grouping is active the sort happens inside the groups: rows are ordered by the
    /// group columns (level order) and then by the clicked column, so the grouping survives
    /// and each group is itself sorted. Sorting a grouping column flips that grouping level
    /// instead of producing a tie-breaker that never applies.
    /// </remarks>
    internal void ApplyColumnSort(CustomResultComparer comparer, ListSortDirection direction)
    {
        if (CurrentResultsTable is null)
        {
            return;
        }

        if (IsSpillMode && _spillStore is not null)
        {
            _ = ApplySpillSortAsync(
                comparer.Index,
                direction == ListSortDirection.Descending);
            return;
        }

        CurrentResultsTable.ColumnsToSort.Clear();
        CurrentResultsTable.ColumnsToSort.Add(new TableOfSqlResults.SortInfo
        {
            ColNumber = comparer.Index,
            SortDirection = direction,
            Comparer = comparer
        });

        List<int> groupColumnIndices = GetActiveGroupColumnIndices();

        if (groupColumnIndices.Count > 0)
        {
            // Sort inside groups and rebuild the grouped view in one pass. The plan's row
            // order is the sort the user asked for, so the table follows it too.
            RequestGroupedView(groupColumnIndices, reorderFilteredRows: true, allowBackground: true);
            return;
        }

        _requestedGroupColumnIndices = null;
        DropUnfilteredGroupedView();
        ViewBridge?.SuspendGridBinding();
        try
        {
            CurrentResultsTable.SortFilteredRows();
            GridCollectionView = new DataGridCollectionView(CurrentResultsTable.FilteredRows);
        }
        finally
        {
            ViewBridge?.ResumeGridBinding();
        }
    }

    private async Task ApplySpillSortAsync(int columnIndex, bool descending)
    {
        ResultSpillStore? store = _spillStore;
        if (store is null)
        {
            return;
        }

        IReadOnlyList<SpillSortKey> sort = [new SpillSortKey(columnIndex, descending)];
        _spillSort = sort;

        int pageSize = SpillPageSize;

        try
        {
            using (await _spillOperationGate.LockAsync())
            {
                int version = Interlocked.Increment(ref _spillOperationVersion);
                if (!ReferenceEquals(store, _spillStore))
                {
                    return;
                }

                IReadOnlyList<object?[]> page = await Task.Run(() => store.ReadPage(0, pageSize, sort));
                if (version != Volatile.Read(ref _spillOperationVersion) || !ReferenceEquals(store, _spillStore))
                {
                    return;
                }

                ViewBridge?.SuspendGridBinding();
                try
                {
                    ApplySpillPageRows(page, 0);
                    GridCollectionView = new DataGridCollectionView(CurrentResultsTable.FilteredRows);
                    RowsLoadingMessage = BuildSpillStatusMessage();
                }
                finally
                {
                    ViewBridge?.ResumeGridBinding();
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            RowsLoadingMessage = $"Sort failed: {ex.Message}";
        }
        finally
        {
            NotifySpillCommands();
        }
    }

    // ------------------------------------------------------------------
    // Selection statistics
    // ------------------------------------------------------------------

    /// <summary>
    /// Updates the status-bar summary for the current cell/row selection.
    /// </summary>
    public void UpdateSelectionStats(IReadOnlyList<DataGridCellInfo> selectedCells, IResultGridStatsService statsService)
    {
        var currentResultsTable = CurrentResultsTable;
        if (currentResultsTable is null)
        {
            SelectedColumnCells = [];
            StatsText = "Selected 0 cells | Sum 0.000 | Count 0 | Distinct 0 | Min - | Max -";
            return;
        }

        var result = statsService.CalculateStats(selectedCells, currentResultsTable);
        SelectedColumnCells = result.SelectedValues;
        StatsText = result.ToDisplayString();
    }

    /// <summary>Status text for a single selected cell (no numeric aggregation).</summary>
    public void SetSingleCellSelectionSummary()
    {
        SelectedColumnCells = [];
        StatsText = "Selected 1 cell";
    }
}
