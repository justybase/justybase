using System.Diagnostics;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JustyBase.Services.DataGrid;
using JustyBase.ViewModels.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Regression coverage for grouping a result grid. Group headers must show the real
/// column value and each distinct value must be its own group: the previous
/// <see cref="DataGridPathGroupDescription"/> path resolves <c>Fields[index]</c> through
/// reflection that the Native AOT build trims, so every row collapsed into one group
/// labelled <c>&lt;NULL&gt;</c>.
/// </summary>
public sealed class SqlResultsGroupingHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task GroupByColumn_ShowsRealGroupKeysInOrder()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // Column "B" holds a distinct integer per row, so grouping must yield one
            // group per value, ordered ascending by the grouped column.
            vm.ToggleGroupByColumn("B", new ResultGridGroupingService());
            Dispatcher.UIThread.RunJobs();

            var groups = vm.GridCollectionView.Groups!
                .Cast<DataGridCollectionViewGroup>()
                .Select(group => (Key: group.Key, Items: group.ItemCount))
                .ToList();

            Assert.NotEmpty(groups);
            Assert.DoesNotContain(groups, static g => g.Key is null);
            Assert.DoesNotContain(groups, static g => g.Key!.ToString()!.StartsWith("<NULL>", StringComparison.Ordinal));
            Assert.Equal(100, groups.Count);
            Assert.All(groups, static g => Assert.Equal(1, g.Items));
            Assert.Equal(
                Enumerable.Range(0, 100).Select(static i => (object)i).ToList(),
                groups.Select(static g => g.Key).ToList());

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public Task GroupByFirstColumn_ShowsRealGroupKeys()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // Column "A" holds 100 distinct strings; the old path-based grouping put
            // them all in one NULL group.
            vm.ToggleGroupByColumn("A", new ResultGridGroupingService());
            Dispatcher.UIThread.RunJobs();

            var groups = vm.GridCollectionView.Groups!
                .Cast<DataGridCollectionViewGroup>()
                .Select(group => group.Key)
                .ToList();

            Assert.Equal(100, groups.Count);
            Assert.All(groups, static key => Assert.IsType<string>(key));
            Assert.DoesNotContain(groups, static k => k!.ToString()!.StartsWith("<NULL>", StringComparison.Ordinal));

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public Task GroupByColumn_WithManyDistinctValues_StaysFast()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 40_000;

            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;

            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["TS", "SKU"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.DateTime, TypeCode.String]);
            table.Rows.Clear();
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow
                {
                    Fields = [new DateTime(2024, 1, 1).AddSeconds(i), "SKU" + (i % 100)]
                });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridCollectionView = new DataGridCollectionView(table.FilteredRows);

            var groupingService = new ResultGridGroupingService();
            vm.ViewBridge = null; // measure the collection view rebuild only; the grid is not shown here
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            vm.ToggleGroupByColumn("TS", groupingService);

            // 40k rows are planned off the UI thread; wait for the plan to be applied.
            await vm.GroupingCompletion;
            stopwatch.Stop();

            Assert.Single(vm.GridCollectionView.GroupDescriptions);
            // Every timestamp is distinct, so the materialized group count is capped by the
            // grouping window instead of creating 40k group objects.
            Assert.Equal(SqlResultsViewModel.GroupLimit, vm.GridCollectionView.Groups!.Count);
            Assert.NotNull(vm.LastGroupPlan);
            Assert.True(vm.LastGroupPlan!.IsWindowed);
            Assert.Equal(rowCount, vm.LastGroupPlan.TotalGroupCount);
            Assert.Equal(SqlResultsViewModel.GroupLimit, vm.LastGroupPlan.VisibleGroupCount);
            Assert.Equal(rowCount, vm.LastGroupPlan.Rows.Count);
            Assert.Equal(SqlResultsViewModel.GroupLimit, vm.LastGroupPlan.VisibleRowCount);
            Assert.Contains("showing first", vm.RowsLoadingMessage);

            if (Environment.GetEnvironmentVariable("JUSTYBASE_GROUP_DIAG") == "1")
            {
                Assert.Fail($"Toggle took {stopwatch.Elapsed.TotalMilliseconds:N0} ms");
            }

            // The window keeps the number of grid groups bounded, so grouping a high-cardinality
            // column no longer scales with the number of distinct values. Generous CI ceiling.
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                $"Grouping {rowCount:N0} distinct values took {stopwatch.Elapsed.TotalMilliseconds:N0} ms.");

            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Grouping by one, two and three levels must stay fast and produce one header per key at
    /// every level. The three-level case is where the grid used to do the most work: one weak
    /// subscription per group, per level.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task GroupingBySeveralLevels_StaysFast(int levels)
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 20_000;
            const int taxValues = 2_500;

            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["REGION", "STATUS", "TAX", "EVENT_ID"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.String, TypeCode.String, TypeCode.Int32, TypeCode.Int32]);
            table.Rows.Clear();
            string[] regions = ["EU", "US", "APAC"];
            string[] statuses = ["PAID", "SHIPPED", "HOLD", "NEW"];
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow
                {
                    Fields = [regions[i % regions.Length], statuses[i % statuses.Length], i % taxValues, i]
                });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridCollectionView = new DataGridCollectionView(table.FilteredRows);

            var window = new Window { Width = 1200, Height = 700, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var groupingService = new ResultGridGroupingService();
            var stopwatch = Stopwatch.StartNew();
            foreach (string column in new[] { "TAX", "STATUS", "REGION" }.Take(levels))
            {
                vm.ToggleGroupByColumn(column, groupingService);
                Dispatcher.UIThread.RunJobs();
            }

            stopwatch.Stop();
            var bound = (DataGridCollectionView)view.FindControl<DataGrid>("ResultDataGrid")!.ItemsSource!;
            Assert.Equal(levels, bound.GroupDescriptions.Count);
            Assert.Equal(taxValues, bound.Groups!.Count);
            Assert.Equal(
                bound.Groups!.Count,
                bound.Groups!.Cast<DataGridCollectionViewGroup>().Select(static g => g.Key).Distinct().Count());
            Assert.Equal(rowCount, bound.Groups!.Cast<DataGridCollectionViewGroup>().Sum(static g => g.ItemCount));

            if (Environment.GetEnvironmentVariable("JUSTYBASE_GROUP_DIAG") == "1")
            {
                Assert.Fail($"{levels} levels took {stopwatch.Elapsed.TotalMilliseconds:N0} ms");
            }

            // Generous CI ceiling; the measured time in the local grid is well below 200 ms.
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(4),
                $"Grouping {rowCount:N0} rows on {levels} levels took {stopwatch.Elapsed.TotalMilliseconds:N0} ms.");

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Grouping a high-cardinality column must not realize rows inside the collapsed top-level
    /// groups: the grid only creates header containers, so the 50k-row case stops paying for
    /// thousands of leaf rows on attach. A low-cardinality grouping stays expanded.
    /// </summary>
    [Theory]
    [InlineData(8, 400)]
    [InlineData(2_500, 25_000)]
    public Task Grouping_CollapsesHighCardinalityGroupsAndKeepsSmallOnesExpanded(int taxValues, int rowCount)
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["TAX", "EVENT_ID"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.Int32, TypeCode.Int32]);
            table.Rows.Clear();
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow { Fields = [i % taxValues, i] });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridCollectionView = new DataGridCollectionView(table.FilteredRows);

            var window = new Window { Width = 1200, Height = 700, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var grid = view.FindControl<DataGrid>("ResultDataGrid")!;
            vm.ToggleGroupByColumn("TAX", new ResultGridGroupingService());
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // Small groupings stay expanded; fork builds collapse high-cardinality groupings
            // so no leaf row gets realized. Stock ProDataGrid lacks DefaultGroupExpansion, so
            // groups stay expanded there. RowGroupInfo.IsVisible is read through reflection
            // because the grid keeps that table internal.
            var flags = ReadGroupVisibilityFlags(grid);
            bool supportsCollapsedDefault = typeof(DataGrid).GetProperty("DefaultGroupExpansion") is not null;
            bool expectCollapsed = supportsCollapsedDefault && taxValues > 60;
            Assert.Equal(taxValues, vm.GridCollectionView.Groups!.Count);
            Assert.Equal(taxValues, flags.Count);
            Assert.All(flags, visible => Assert.Equal(!expectCollapsed, visible));

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    private static List<bool> ReadGroupVisibilityFlags(DataGrid grid)
    {
        var tableProperty = typeof(DataGrid).GetProperty(
            "RowGroupHeadersTable",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var table = tableProperty?.GetValue(grid);
        var getIndexes = table?.GetType().GetMethod("GetIndexes", System.Type.EmptyTypes);
        var getValueAt = table?.GetType().GetMethod("GetValueAt", [typeof(int)]);
        var result = new List<bool>();
        if (table is null || getIndexes is null || getValueAt is null)
        {
            return result;
        }

        foreach (object slot in (System.Collections.IEnumerable)getIndexes.Invoke(table, null)!)
        {
            object? info = getValueAt.Invoke(table, [slot]);
            var isVisible = info?.GetType().GetProperty("IsVisible")?.GetValue(info);
            if (isVisible is bool visible)
            {
                result.Add(visible);
            }
        }

        return result;
    }

    /// <summary>
    /// Sorting a grouped grid must not split one key into several group headers. The grid's
    /// sorting model rewrites <c>SortDescriptions</c>; when that cleared the "data is in group
    /// order" invariant while the flag stayed set, the same key produced repeated headers
    /// (e.g. two separate PAID groups). A header click now goes through the result-grid
    /// sorting adapter and <c>ApplyColumnSort</c> instead of raw <c>SortDescriptions</c>.
    /// </summary>
    [Fact]
    public Task SortingAfterGrouping_KeepsSingleGroupPerKey()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["STATUS", "EVENT_ID"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.String, TypeCode.Int32]);
            table.Rows.Clear();
            string[] statuses = ["PAID", "SHIPPED", "DELIVERED", "RETURNED", "CANCELLED", "HOLD", "REVIEW", "NEW", "PAID"];
            for (int i = 0; i < statuses.Length; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow { Fields = [statuses[i], i + 1] });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridCollectionView = new DataGridCollectionView(table.FilteredRows);
            Dispatcher.UIThread.RunJobs();

            vm.ToggleGroupByColumn("STATUS", new ResultGridGroupingService());
            Dispatcher.UIThread.RunJobs();

            // Sort by the non-grouped column exactly the way a header click does.
            var grid = view.FindControl<DataGrid>("ResultDataGrid")!;
            var column = grid.Columns[1];
            var comparer = (JustyBase.Helpers.CustomResultComparer)((DataGridBoundColumn)column).CustomSortComparer!;
            column.SortDirection = System.ComponentModel.ListSortDirection.Descending;
            vm.ApplyColumnSort(comparer, System.ComponentModel.ListSortDirection.Descending);
            Dispatcher.UIThread.RunJobs();

            var keys = vm.GridCollectionView.Groups!
                .Cast<DataGridCollectionViewGroup>()
                .Select(static group => group.Key)
                .ToList();

            Assert.Equal(keys.Count, keys.Distinct().Count());
            Assert.Equal(8, keys.Count);
            Assert.Empty(vm.GridCollectionView.SortDescriptions);

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Sorting a column while grouping is active sorts inside the groups; the grouping levels
    /// must survive instead of being thrown away.
    /// </summary>
    [Fact]
    public Task SortingAfterGrouping_KeepsGroupingLevels()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            vm.ToggleGroupByColumn("B", new ResultGridGroupingService());
            Dispatcher.UIThread.RunJobs();
            int groupsBefore = vm.GridCollectionView.Groups!.Count;

            var comparer = new JustyBase.Helpers.CustomResultComparer(TypeCode.Int32, 0);
            vm.ApplyColumnSort(comparer, System.ComponentModel.ListSortDirection.Descending);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(vm.GridCollectionView.GroupDescriptions);
            Assert.Equal(groupsBefore, vm.GridCollectionView.Groups!.Count);

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Sorting the grouped column itself must reverse the group order (not just produce an
    /// empty tie-breaker inside each one-row group). Group keys stay sorted by the comparer
    /// with the requested direction applied.
    /// </summary>
    [Fact]
    public Task SortingByGroupedColumn_ReversesGroupOrder()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            vm.ToggleGroupByColumn("B", new ResultGridGroupingService());
            Dispatcher.UIThread.RunJobs();

            var ascending = vm.GridCollectionView.Groups!
                .Cast<DataGridCollectionViewGroup>()
                .Select(static group => (int)group.Key!)
                .ToList();
            Assert.Equal(ascending.OrderBy(static key => key), ascending);

            var comparer = new JustyBase.Helpers.CustomResultComparer(TypeCode.Int32, 1);
            vm.ApplyColumnSort(comparer, System.ComponentModel.ListSortDirection.Descending);
            Dispatcher.UIThread.RunJobs();

            var descending = vm.GridCollectionView.Groups!
                .Cast<DataGridCollectionViewGroup>()
                .Select(static group => (int)group.Key!)
                .ToList();
            Assert.Equal(ascending.Count, descending.Count);
            Assert.Equal(descending.OrderByDescending(static key => key), descending);
            Assert.NotEqual(ascending, descending);

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Searching rebuilds the collection view for the filtered rows. The grouping levels live
    /// on that view, so they have to be carried over or the grid silently ungroups itself while
    /// the grouped-columns bar still lists the columns.
    /// </summary>
    [Fact]
    public Task ApplyingSearchText_KeepsGroupingLevels()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            vm.ToggleGroupByColumn("B", new ResultGridGroupingService());
            Dispatcher.UIThread.RunJobs();
            int groupsBefore = vm.GridCollectionView.Groups!.Count;

            // No-op search service: the filter searches nothing, but the view is rebuilt.
            vm.ApplyFilterSearch(Moq.Mock.Of<IResultGridSearchService>());
            Dispatcher.UIThread.RunJobs();

            Assert.Single(vm.GridCollectionView.GroupDescriptions);
            Assert.Equal(groupsBefore, vm.GridCollectionView.Groups!.Count);
            Assert.Contains("B", vm.GroupedColumns);

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Reordering grouping levels (the TAX/STATUS drag in the grouped-columns bar) must rebuild
    /// the same rows under the new level order, with one header per key and rows sorted inside
    /// each group. This is the scenario that used to take seconds for a two-level grouping over
    /// a large result.
    /// </summary>
    [Fact]
    public Task ReorderingGroupingLevels_KeepsRowsAndUniqueKeys()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 20_000;

            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["STATUS", "TAX", "EVENT_ID"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.String, TypeCode.Int32, TypeCode.Int32]);
            table.Rows.Clear();
            string[] statuses = ["PAID", "SHIPPED", "DELIVERED", "RETURNED", "CANCELLED", "HOLD", "REVIEW", "NEW"];
            int taxValues = rowCount / statuses.Length;
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow
                {
                    Fields = [statuses[i % statuses.Length], i % taxValues, i]
                });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridCollectionView = new DataGridCollectionView(table.FilteredRows);

            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var groupingService = new ResultGridGroupingService();
            vm.ToggleGroupByColumn("STATUS", groupingService);
            vm.ToggleGroupByColumn("TAX", groupingService);
            Dispatcher.UIThread.RunJobs();

            // STATUS -> TAX becomes TAX -> STATUS.
            vm.MoveGroup("TAX", "STATUS", groupingService);
            Dispatcher.UIThread.RunJobs();

            var descriptions = vm.GridCollectionView.GroupDescriptions
                .Select(static description => description.PropertyName)
                .ToList();
            Assert.Equal(["TAX", "STATUS"], descriptions);

            var groups = vm.GridCollectionView.Groups!
                .Cast<DataGridCollectionViewGroup>()
                .ToList();
            Assert.Equal(taxValues, groups.Count);
            Assert.Equal(groups.Count, groups.Select(static group => group.Key).Distinct().Count());
            Assert.Equal(rowCount, groups.Sum(static group => group.ItemCount));

            var keys = groups.Select(static group => (int)group.Key!).ToList();
            Assert.Equal(keys.OrderBy(static key => key), keys);

            var innerGroups = groups[0].Items.Cast<DataGridCollectionViewGroup>().ToList();
            Assert.NotEmpty(innerGroups);
            Assert.Equal(groups[0].ItemCount, innerGroups.Sum(static group => group.ItemCount));
            Assert.Equal(
                innerGroups.Count,
                innerGroups.Select(static group => group.Key).Distinct().Count());

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Removing the last grouping level must restore the header sort instead of leaving the rows
    /// in grouping order.
    /// </summary>
    [Fact]
    public Task RemovingLastGroupingLevel_RestoresHeaderSort()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var window = new Window { Width = 800, Height = 500, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var groupingService = new ResultGridGroupingService();
            vm.ToggleGroupByColumn("B", groupingService);
            Dispatcher.UIThread.RunJobs();

            var descending = new JustyBase.Helpers.CustomResultComparer(TypeCode.Int32, 1);
            vm.ApplyColumnSort(descending, System.ComponentModel.ListSortDirection.Descending);
            Dispatcher.UIThread.RunJobs();

            // Grouped and sorted descending inside the groups.
            var grouped = vm.GridCollectionView.Groups!.Cast<DataGridCollectionViewGroup>().ToList();
            var groupedValues = grouped.SelectMany(static group => group.Items.Cast<JustyBase.Models.TableRow>())
                .Select(static row => (int)row.Fields[1]!)
                .ToList();
            Assert.Equal(groupedValues.OrderByDescending(static value => value), groupedValues);

            vm.ToggleGroupByColumn("B", groupingService);
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(vm.GridCollectionView.GroupDescriptions);
            var ungrouped = vm.GridCollectionView.OfType<JustyBase.Models.TableRow>()
                .Select(static row => (int)row.Fields[1]!)
                .ToList();
            Assert.Equal(ungrouped.OrderByDescending(static value => value), ungrouped);

            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Adding a near-unique second level used to hide every status after the first: that status
    /// alone exhausted the header budget, so the row window closed there and the grid showed
    /// only CANCELLED. Every top-level group must stay visible; only a nested level may be left
    /// out when the header budget is exceeded.
    /// </summary>
    [Fact]
    public Task GroupingStatusThenUniqueEventId_KeepsEveryStatusGroup()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 60_000;
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["STATUS", "EVENT_ID"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.String, TypeCode.Int32]);
            table.Rows.Clear();
            string[] statuses = ["PAID", "CANCELLED", "SHIPPED", "HOLD", "NEW", "PAID", "CANCELLED", "SHIPPED"];
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow { Fields = [statuses[i % statuses.Length], i] });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridCollectionView = new DataGridCollectionView(table.FilteredRows);

            var window = new Window { Width = 1200, Height = 700, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var groupingService = new ResultGridGroupingService();
            vm.ToggleGroupByColumn("STATUS", groupingService);
            await vm.GroupingCompletion;
            Dispatcher.UIThread.RunJobs();

            vm.ToggleGroupByColumn("EVENT_ID", groupingService);
            await vm.GroupingCompletion;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var plan = vm.LastGroupPlan!;
            Assert.False(plan.HasDroppedLevels);
            Assert.Equal([0, 1], plan.GroupColumnIndices);
            Assert.Equal(5, plan.TotalGroupCount);
            Assert.Equal(5, vm.GridCollectionView.Groups!.Count);
            Assert.Equal(
                ["CANCELLED", "HOLD", "NEW", "PAID", "SHIPPED"],
                vm.GridCollectionView.Groups!
                    .Cast<DataGridCollectionViewGroup>()
                    .Select(static group => group.Key!.ToString()));

            window.Close();
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Filtering a grouped result must not ungroup it, and clearing the text filter restores the
    /// exact view from before the filter instead of rebuilding every group object. The reference
    /// check is what proves the cache path was taken.
    /// </summary>
    [Fact]
    public Task ClearingTextFilter_RestoresGroupedViewWithoutRebuild()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 60_000;
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["STATUS", "EVENT_ID"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.String, TypeCode.Int32]);
            table.Rows.Clear();
            string[] statuses = ["PAID", "CANCELLED", "SHIPPED", "HOLD", "NEW"];
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow { Fields = [statuses[i % statuses.Length], i] });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridCollectionView = new DataGridCollectionView(table.FilteredRows);

            var window = new Window { Width = 1200, Height = 700, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var groupingService = new ResultGridGroupingService();
            vm.ToggleGroupByColumn("STATUS", groupingService);
            await vm.GroupingCompletion;
            vm.ToggleGroupByColumn("EVENT_ID", groupingService);
            await vm.GroupingCompletion;
            window.UpdateLayout();

            var groupedView = vm.GridCollectionView;
            var search = new ResultGridSearchService();
            vm.SearchText = "PAID";
            vm.ContainsGeneralSearch = true;
            vm.ApplyFilterSearch(search);
            window.UpdateLayout();

            Assert.Equal(12_000, vm.GridCollectionView.Count);
            Assert.Single(vm.GridCollectionView.Groups!);
            Assert.NotSame(groupedView, vm.GridCollectionView);

            vm.SearchText = "";
            vm.ApplyFilterSearch(search);
            window.UpdateLayout();

            Assert.Same(groupedView, vm.GridCollectionView);
            Assert.Equal(rowCount, vm.GridCollectionView.Count);
            Assert.Equal(statuses.Length, vm.GridCollectionView.Groups!.Count);
            Assert.Equal(rowCount, table.FilteredRows.Count);
            Assert.Equal(["STATUS", "EVENT_ID"], vm.GroupedColumns);

            window.Close();
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Large results use the flat (TanStack-style) grouping layout: only the group headers and
    /// the leaves of expanded groups are in the row sequence, so the scrollbar covers every
    /// expanded row while counts still describe all rows of the result.
    /// </summary>
    [Fact]
    public Task LargeResult_UsesFlatVirtualGroupingWithFullRowReachability()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 100_000;
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["STATUS", "EVENT_ID"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.String, TypeCode.Int32]);
            table.Rows.Clear();
            string[] statuses = ["PAID", "CANCELLED", "SHIPPED", "HOLD", "NEW"];
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow { Fields = [statuses[i % statuses.Length], i] });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);

            var window = new Window { Width = 1200, Height = 700, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var service = new ResultGridGroupingService();
            var stopwatch = Stopwatch.StartNew();
            vm.ToggleGroupByColumn("STATUS", service);
            await vm.GroupingCompletion;
            vm.ToggleGroupByColumn("EVENT_ID", service);
            await vm.GroupingCompletion;
            window.UpdateLayout();
            long groupMs = stopwatch.ElapsedMilliseconds;

            Assert.True(vm.IsVirtualGrouping);
            Assert.IsType<JustyBase.Services.DataGrid.ResultGridVirtualCollectionView>(vm.GridItems);
            Assert.Equal(5, vm.VirtualRowCount); // collapsed: only the five top-level headers
            var header = (JustyBase.Services.DataGrid.VirtualGroupHeaderRow)vm.GetVirtualRow(0)!;
            Assert.Equal(20_000, header.Count); // count over all matching rows

            vm.ToggleVirtualGroup(header.Path);
            // Expanding STATUS exposes its 20 000 nested EVENT_ID groups; the virtual count
            // covers every one of them plus their leaves, while nothing is materialized.
            Assert.Equal(1 + 20_000 + 4, vm.VirtualRowCount);
            Assert.True(((JustyBase.Services.DataGrid.VirtualGroupHeaderRow)vm.GetVirtualRow(0)!).IsExpanded);

            var nested = (JustyBase.Services.DataGrid.VirtualGroupHeaderRow)vm.GetVirtualRow(1)!;
            stopwatch.Restart();
            vm.ToggleVirtualGroup(nested.Path);
            window.UpdateLayout();
            long expandLeafMs = stopwatch.ElapsedMilliseconds;
            var groupingIndex = ((JustyBase.Services.DataGrid.ResultGridVirtualCollectionView)vm.GridItems!).Grouping;
            Assert.Same(groupingIndex.OrderedRows[0], vm.GetVirtualRow(2));
            Assert.True(groupingIndex.IndexOf(groupingIndex.OrderedRows[0]) >= 0);

            var grid = view.FindControl<DataGrid>("ResultDataGrid")!;
            stopwatch.Restart();
            grid.ScrollIntoView(vm.GetVirtualRow(vm.VirtualRowCount - 1), grid.Columns[0]);
            window.UpdateLayout();
            long scrollEndMs = stopwatch.ElapsedMilliseconds;

            var search = new ResultGridSearchService();
            vm.SearchText = "PAID";
            vm.ContainsGeneralSearch = true;
            stopwatch.Restart();
            vm.ApplyFilterSearch(search);
            window.UpdateLayout();
            long filterMs = stopwatch.ElapsedMilliseconds;
            int filteredRows = vm.VirtualRowCount;

            vm.SearchText = "";
            stopwatch.Restart();
            vm.ApplyFilterSearch(search);
            window.UpdateLayout();
            long clearMs = stopwatch.ElapsedMilliseconds;

            if (Environment.GetEnvironmentVariable("JUSTYBASE_GROUP_DIAG") == "1")
            {
                Assert.Fail($"virtual grouping: group={groupMs}ms expandLeaf={expandLeafMs}ms " +
                    $"scrollEnd={scrollEndMs}ms filter={filterMs}ms (rows={filteredRows}) " +
                    $"clear={clearMs}ms (rows={vm.VirtualRowCount})");
            }

            window.Close();
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Column aggregates (sum, count, ...) must work while grouping: every group header shows
    /// the aggregate for the configured columns, computed over that group's rows. The grouping
    /// column becomes the leftmost frozen column so labels survive horizontal scrolling, and a
    /// two-level grouping marks nested headers with the indentation classes.
    /// </summary>
    [Fact]
    public Task LargeResult_GroupHeaders_ShowColumnAggregatesAndFrozenLabelColumn()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 120_000;
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["EVENT_ID", "STATUS", "AMOUNT"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.Int32, TypeCode.String, TypeCode.Decimal]);
            table.Rows.Clear();
            string[] statuses = ["PAID", "CANCELLED", "SHIPPED", "HOLD", "NEW"];
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow { Fields = [i, statuses[i % statuses.Length], i] });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridVisible = true;

            var window = new Window { Width = 1200, Height = 700, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            int statusColumn = table.Headers.IndexOf("STATUS");
            int amountColumn = table.Headers.IndexOf("AMOUNT");
            vm.ColumnSummaries[amountColumn] = JustyBase.Models.ColumnSummaryType.Sum;
            vm.ColumnSummaries[statusColumn] = JustyBase.Models.ColumnSummaryType.Count;

            vm.ToggleGroupByColumn("STATUS", new ResultGridGroupingService());
            await vm.GroupingCompletion;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // STATUS is the grouping column: leftmost and frozen.
            var grid = view.FindControl<DataGrid>("ResultDataGrid")!;
            Assert.Equal(0, grid.Columns[statusColumn].DisplayIndex);
            Assert.Equal(1, grid.FrozenColumnCount);

            var first = (JustyBase.Services.DataGrid.VirtualGroupHeaderRow)vm.GetVirtualRow(0)!;
            Assert.NotNull(first.Aggregates);
            Assert.True(first.Aggregates!.TryGetValue(statusColumn, out string? countText));
            Assert.Equal($"# {first.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}", countText);
            Assert.True(first.Aggregates.TryGetValue(amountColumn, out string? sumText));
            Assert.StartsWith("Σ ", sumText, StringComparison.Ordinal);

            string label = (string)JustyBase.Services.DataGrid.ResultGridColumnFactory.GetCellValue(first, statusColumn)!;
            Assert.Contains(first.Display, label, StringComparison.Ordinal);
            Assert.Equal(sumText, JustyBase.Services.DataGrid.ResultGridColumnFactory.GetCellValue(first, amountColumn));

            window.Close();
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// The label cell of a group row carries the accent rail class and the aggregated column
    /// carries the muted aggregate class; data rows must never keep either mark after the
    /// containers are recycled. Cells are realized after <c>LoadingRow</c>, so this also guards
    /// the cell lifecycle hook the view relies on.
    /// </summary>
    [Fact]
    public Task LargeResult_GroupRows_MarkLabelAndAggregateCells()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 120_000;
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["STATUS", "EVENT_ID", "AMOUNT"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.String, TypeCode.Int32, TypeCode.Decimal]);
            table.Rows.Clear();
            string[] statuses = ["PAID", "CANCELLED", "SHIPPED", "HOLD", "NEW"];
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow { Fields = [statuses[i % statuses.Length], i, i] });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridVisible = true;

            var window = new Window { Width = 1200, Height = 700, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            vm.ColumnSummaries[table.Headers.IndexOf("AMOUNT")] = JustyBase.Models.ColumnSummaryType.Sum;
            vm.ToggleGroupByColumn("STATUS", new ResultGridGroupingService());
            await vm.GroupingCompletion;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var header = (JustyBase.Services.DataGrid.VirtualGroupHeaderRow)vm.GetVirtualRow(0)!;
            Assert.Contains("STATUS = ", header.Label, StringComparison.Ordinal);
            vm.ToggleVirtualGroup(header.Path);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var grid = view.FindControl<DataGrid>("ResultDataGrid")!;
            var rows = grid.GetVisualDescendants().OfType<DataGridRow>()
                .OrderBy(static r => r.Bounds.Top)
                .ToList();

            DataGridRow groupRow = rows.First(static r => r.DataContext is JustyBase.Services.DataGrid.VirtualGroupHeaderRow);
            DataGridRow dataRow = rows.First(static r => r.DataContext is JustyBase.Models.TableRow);

            DataGridCell labelCell = GetCell(groupRow, displayIndex: 0);
            Assert.Contains("virtualGroupLabelCell", labelCell.Classes);
            Assert.Contains("virtualGroupAggregateCell", GetCell(groupRow, displayIndex: 2).Classes);

            foreach (DataGridCell cell in dataRow.GetVisualDescendants().OfType<DataGridCell>())
            {
                Assert.DoesNotContain("virtualGroupLabelCell", cell.Classes);
                Assert.DoesNotContain("virtualGroupAggregateCell", cell.Classes);
            }

            window.Close();
            return true;
        }, CancellationToken.None);
    }

    private static DataGridCell GetCell(DataGridRow row, int displayIndex)
        => row.GetVisualDescendants()
            .OfType<DataGridCell>()
            .First(cell => cell.OwningColumn?.DisplayIndex == displayIndex);

    /// <summary>
    /// Sorting a grouped large result rebuilds the flat grouping index. That rebuild must not
    /// leave the flat layout first: doing so restored the grouping column's original position and
    /// the vertical grid lines for the duration of the background plan, which read as the
    /// grouping column jumping away and back. The expanded groups and the grid's view instance
    /// must survive the sort as well.
    /// </summary>
    [Fact]
    public Task LargeResult_SortingGroupedResult_KeepsGroupingColumnFrozenAndExpansion()
    {
        Assert.NotNull(Session);
        return Session!.Dispatch(async () =>
        {
            const int rowCount = 120_000;
            var view = SqlResultsFindFlowHeadlessTests.CreateView(out SqlResultsViewModel vm);
            using var vmLease = vm;
            var table = vm.CurrentResultsTable;
            table.Headers.Clear();
            table.Headers.AddRange(["STATUS", "EVENT_ID", "AMOUNT"]);
            table.TypeCodes.Clear();
            table.TypeCodes.AddRange([TypeCode.String, TypeCode.Int32, TypeCode.Decimal]);
            table.Rows.Clear();
            string[] statuses = ["PAID", "CANCELLED", "SHIPPED", "HOLD", "NEW"];
            for (int i = 0; i < rowCount; i++)
            {
                table.Rows.Add(new JustyBase.Models.TableRow { Fields = [statuses[i % statuses.Length], i, i] });
            }

            table.FilteredRows.Clear();
            table.FilteredRows.AddRange(table.Rows);
            vm.GridVisible = true;

            var window = new Window { Width = 1200, Height = 700, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var grid = view.FindControl<DataGrid>("ResultDataGrid")!;
            vm.ToggleGroupByColumn("STATUS", new ResultGridGroupingService());
            await vm.GroupingCompletion;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var header = (JustyBase.Services.DataGrid.VirtualGroupHeaderRow)vm.GetVirtualRow(0)!;
            vm.ToggleVirtualGroup(header.Path);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            int statusColumn = table.Headers.IndexOf("STATUS");
            int expandedRows = vm.VirtualRowCount;
            object gridItemsBefore = vm.GridItems!;
            int frozenBefore = grid.FrozenColumnCount;

            // Watch the frozen count while the background plan runs: leaving the flat layout
            // would drop it to the pinned-column count and restore the label column position.
            var frozenCounts = new List<int>();
            grid.PropertyChanged += (_, args) =>
            {
                if (args.Property == DataGrid.FrozenColumnCountProperty)
                {
                    frozenCounts.Add(grid.FrozenColumnCount);
                }
            };

            var comparer = new JustyBase.Helpers.CustomResultComparer(TypeCode.Int32, 1);
            vm.ApplyColumnSort(comparer, System.ComponentModel.ListSortDirection.Descending);
            grid.Columns[1].SortDirection = System.ComponentModel.ListSortDirection.Descending;
            await vm.GroupingCompletion;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // The grid stayed in the flat layout for the whole sort.
            Assert.DoesNotContain(frozenCounts, count => count < frozenBefore);
            Assert.Equal(0, grid.Columns[statusColumn].DisplayIndex);
            Assert.Equal(frozenBefore, grid.FrozenColumnCount);

            // Expanded groups survived the rebuild, so the visible row count is unchanged.
            Assert.Equal(expandedRows, vm.VirtualRowCount);
            Assert.True(vm.IsVirtualGrouping);
            // The grid was never rebound to a new view object.
            Assert.Same(gridItemsBefore, vm.GridItems);
            Assert.Empty(vm.GridCollectionView.SortDescriptions);

            // The header sort was applied inside the groups, not just redrawn: leaves of the
            // expanded group and the table's own row order now run in the requested direction.
            var firstLeaf = vm.GetVirtualRow(1) as JustyBase.Models.TableRow;
            var secondLeaf = vm.GetVirtualRow(2) as JustyBase.Models.TableRow;
            Assert.NotNull(firstLeaf);
            Assert.NotNull(secondLeaf);
            int firstEventId = Convert.ToInt32(firstLeaf.Fields[1]);
            int secondEventId = Convert.ToInt32(secondLeaf.Fields[1]);
            Assert.True(firstEventId > secondEventId,
                $"Expected descending EVENT_ID inside the expanded group, got {firstEventId}, {secondEventId}.");
            Assert.Equal(firstEventId, Convert.ToInt32(vm.CurrentResultsTable.FilteredRows[0].Fields[1]));

            window.Close();
            return true;
        }, CancellationToken.None);
    }
}
