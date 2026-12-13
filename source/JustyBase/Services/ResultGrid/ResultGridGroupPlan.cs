using System.ComponentModel;
using JustyBase.Core.Results;
using JustyBase.Models;

namespace JustyBase.Services.ResultGrid;

/// <summary>
/// Immutable grouping plan computed before the grid view is built.
/// </summary>
/// <remarks>
/// The plan is what lets a large result group without doing that work on the UI thread:
/// <list type="bullet">
/// <item><see cref="Rows"/> is the result ordered by group keys, so the collection view can
/// use its <c>isDataInGroupOrder</c> fast path instead of scanning every group for every row;</item>
/// <item><see cref="GroupKeys"/>, <see cref="GroupCounts"/> and <see cref="GroupStartRows"/> describe
/// the top-level group boundaries, so a group's rows and its size are known without walking the
/// view's group tree or <c>group.Items</c>;</item>
/// <item><see cref="ViewRows"/> is the portion of <see cref="Rows"/> handed to the grid, so the
/// number of materialized group objects stays bounded on a column with tens of thousands of
/// distinct values. The window always cuts on a top-level group boundary, so every visible
/// header owns all of its rows.</item>
/// <item><see cref="GroupColumnIndices"/> are the levels actually materialized. When nesting the
/// requested levels would exceed the header budget, the deepest levels are left out instead of
/// dropping top-level groups: hiding statuses would look like lost data, while a missing nested
/// level is reported in the status line.</item>
/// </list>
/// </remarks>
public sealed class ResultGridGroupPlan
{
    private readonly Dictionary<object, int> _groupIndexByKey;

    public ResultGridGroupPlan(
        List<TableRow> rows,
        List<TableRow> viewRows,
        IReadOnlyList<int> groupColumnIndices,
        IReadOnlyList<int> requestedGroupColumnIndices,
        int[] groupStartRows,
        int[] groupCounts,
        List<object> groupKeys,
        int visibleGroupCount,
        int visibleHeaderCount)
    {
        Rows = rows;
        ViewRows = viewRows;
        GroupColumnIndices = groupColumnIndices;
        RequestedGroupColumnIndices = requestedGroupColumnIndices;
        GroupStartRows = groupStartRows;
        GroupCounts = groupCounts;
        GroupKeys = groupKeys;
        VisibleGroupCount = visibleGroupCount;
        VisibleHeaderCount = visibleHeaderCount;

        _groupIndexByKey = new Dictionary<object, int>(groupKeys.Count, ResultGridGroupKeyComparer.Instance);
        for (int i = 0; i < groupKeys.Count; i++)
        {
            _groupIndexByKey[groupKeys[i]] = i;
        }
    }

    /// <summary>All rows, ordered by the grouping keys (level order) and the innermost sort.</summary>
    public List<TableRow> Rows { get; }

    /// <summary>Rows handed to the collection view (respects the group window).</summary>
    public List<TableRow> ViewRows { get; }

    /// <summary>Grouping levels materialized in the view, outermost first.</summary>
    public IReadOnlyList<int> GroupColumnIndices { get; }

    /// <summary>
    /// Grouping levels the user asked for, outermost first. Equal to
    /// <see cref="GroupColumnIndices"/> unless <see cref="HasDroppedLevels"/> is true.
    /// </summary>
    public IReadOnlyList<int> RequestedGroupColumnIndices { get; }

    /// <summary>
    /// True when a nested level was left out of the view because nesting it would have exceeded
    /// the header budget. Top-level groups are always kept: dropping them would hide whole keys
    /// (statuses) while the grouping bar still lists the level.
    /// </summary>
    public bool HasDroppedLevels => GroupColumnIndices.Count < RequestedGroupColumnIndices.Count;

    /// <summary>Number of grouping levels in this plan.</summary>
    public int GroupLevels => GroupColumnIndices.Count;

    /// <summary>True when the plan groups at all.</summary>
    public bool IsGrouped => GroupColumnIndices.Count > 0;

    /// <summary>Index into <see cref="Rows"/> of the first row of each top-level group.</summary>
    public int[] GroupStartRows { get; }

    /// <summary>
    /// Number of rows in each top-level group, in view order. Covers every group of the result,
    /// not only the ones inside the window, so status text can report the real totals.
    /// </summary>
    public int[] GroupCounts { get; }

    /// <summary>Grouping keys of each top-level group, in view order (all groups).</summary>
    public List<object> GroupKeys { get; }

    /// <summary>Number of top-level groups inside the view window.</summary>
    public int VisibleGroupCount { get; }

    /// <summary>Number of group headers, all levels, inside the view window.</summary>
    public int VisibleHeaderCount { get; }

    /// <summary>Number of top-level groups in the whole result.</summary>
    public int TotalGroupCount => GroupCounts.Length;

    /// <summary>Number of rows inside the view window.</summary>
    public int VisibleRowCount => ViewRows.Count;

    /// <summary>True when the plan dropped groups to keep the number of grid groups bounded.</summary>
    public bool IsWindowed => VisibleGroupCount < TotalGroupCount;

    /// <summary>
    /// Rows of the top-level group with <paramref name="key"/>. Answers a group count or a
    /// group aggregate without touching the collection view's group tree.
    /// </summary>
    public bool TryGetGroupRows(object? key, out IReadOnlyList<TableRow> rows)
    {
        if (key is not null && _groupIndexByKey.TryGetValue(key, out int index))
        {
            rows = new ResultGridRowRange(Rows, GroupStartRows[index], GroupCounts[index]);
            return true;
        }

        rows = [];
        return false;
    }
}

/// <summary>
/// Read-only window over a row list, used to hand a group's rows to the summary code without
/// copying them.
/// </summary>
public sealed class ResultGridRowRange : IReadOnlyList<TableRow>
{
    private readonly IReadOnlyList<TableRow> _rows;
    private readonly int _start;
    private readonly int _count;

    public ResultGridRowRange(IReadOnlyList<TableRow> rows, int start, int count)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _rows = rows;
        _start = Math.Clamp(start, 0, rows.Count);
        _count = Math.Clamp(count, 0, rows.Count - _start);
    }

    public int Count => _count;

    public TableRow this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _count);
            return _rows[_start + index];
        }
    }

    public IEnumerator<TableRow> GetEnumerator()
    {
        for (int i = 0; i < _count; i++)
        {
            yield return _rows[_start + i];
        }
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Builds <see cref="ResultGridGroupPlan"/> instances without touching the UI collection view.
/// </summary>
/// <remarks>
/// Everything here works on plain lists and comparers, so the expensive part of grouping a
/// large result (ordering the rows, finding the group boundaries and cutting the window) can
/// run on a background thread while the grid keeps showing its current view.
/// </remarks>
public static class ResultGridGroupPlanBuilder
{
    /// <summary>
    /// Default cap on the top-level groups handed to the grid. Above it the collection view
    /// creates one group object and the grid one row-group-info per distinct value, which is
    /// what made grouping 100k rows take seconds. Category and status columns stay far below it.
    /// </summary>
    public const int DefaultGroupLimit = ResultGroupPlan.DefaultGroupLimit;

    /// <summary>
    /// Default cap on the group headers handed to the grid across all levels. A low-cardinality
    /// outer level can still open thousands of nested groups, so the total is bounded as well.
    /// The cap drops the deepest levels, never top-level groups: a real result grouped by
    /// status then by a near-unique id used to lose every status after the first one because
    /// that group alone exhausted the budget.
    /// </summary>
    public const int DefaultHeaderLimit = ResultGroupPlan.DefaultHeaderLimit;

    /// <summary>
    /// Orders <paramref name="rows"/> by the grouping keys, then records the group boundaries
    /// and cuts the row window handed to the grid.
    /// </summary>
    /// <param name="rows">Snapshot of the rows to group; not mutated.</param>
    /// <param name="groupColumnIndices">Grouping levels, outermost first.</param>
    /// <param name="sortColumn">Column of the innermost sort, or -1.</param>
    /// <param name="sortDirection">Direction of the innermost sort.</param>
    /// <param name="groupLimit">Maximum number of top-level groups in the view; zero or a
    /// negative value means "no limit".</param>
    /// <param name="headerLimit">Maximum number of group headers (all levels) in the view; zero
    /// or a negative value means "no limit". When the budget is exceeded the deepest levels are
    /// left out; top-level groups are never dropped because of it.</param>
    /// <param name="cancellationToken">Checked while scanning; a cancelled plan is never applied.</param>
    public static ResultGridGroupPlan Build(
        IReadOnlyList<TableRow> rows,
        IReadOnlyList<int> groupColumnIndices,
        int sortColumn,
        ListSortDirection sortDirection,
        int groupLimit,
        int headerLimit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(groupColumnIndices);

        List<TableRow> ordered = OrderRows(rows, groupColumnIndices, sortColumn, sortDirection, cancellationToken);
        return BuildFromOrderedRows(ordered, groupColumnIndices, groupLimit, headerLimit, cancellationToken);
    }

    /// <summary>
    /// Builds the plan from rows that are already ordered by the grouping keys, e.g. when the
    /// caller already sorted <see cref="TableOfSqlResults.FilteredRows"/> in place. Rows ordered
    /// by every requested level are also ordered for any prefix of those levels, so the header
    /// budget can drop deeper levels without re-ordering.
    /// </summary>
    public static ResultGridGroupPlan BuildFromOrderedRows(
        List<TableRow> orderedRows,
        IReadOnlyList<int> groupColumnIndices,
        int groupLimit,
        int headerLimit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderedRows);
        ArgumentNullException.ThrowIfNull(groupColumnIndices);

        if (groupColumnIndices.Count == 0)
        {
            return new ResultGridGroupPlan(orderedRows, orderedRows, [], [], [], [], [], 0, 0);
        }

        // The row window is decided by the top-level group budget alone: cutting rows because
        // a nested level opened many headers would hide whole top-level groups (statuses).
        // The scan/window/trim computation itself lives in the shared Core plan.
        var selectors = groupColumnIndices
            .Select(ResultGridGroupingFactory.CreateGroupKeySelector)
            .ToArray();
        var computation = ResultGroupPlan.Compute(
            orderedRows,
            selectors,
            ResultGridGroupKeyComparer.Instance,
            groupLimit,
            headerLimit,
            cancellationToken);

        var appliedLevels = new int[computation.AppliedLevelCount];
        for (int i = 0; i < appliedLevels.Length; i++)
        {
            appliedLevels[i] = groupColumnIndices[i];
        }

        int visibleHeaders = 0;
        for (int level = 0; level < appliedLevels.Length; level++)
        {
            visibleHeaders += computation.VisibleHeadersPerLevel[level];
        }

        List<TableRow> viewRows = computation.WindowRows >= orderedRows.Count
            ? orderedRows
            : orderedRows.GetRange(0, computation.WindowRows);

        var keys = new List<object>(computation.Groups.Count);
        var starts = new int[computation.Groups.Count];
        var counts = new int[computation.Groups.Count];
        for (int i = 0; i < computation.Groups.Count; i++)
        {
            keys.Add(computation.Groups[i].KeyValues[0]!);
            starts[i] = computation.Groups[i].StartRow;
            counts[i] = computation.Groups[i].Count;
        }

        return new ResultGridGroupPlan(
            orderedRows,
            viewRows,
            appliedLevels,
            groupColumnIndices,
            starts,
            counts,
            keys,
            computation.VisibleGroups,
            visibleHeaders);
    }

    // Boundary scan, window cut and level trimming live in the shared Core ResultGroupPlan.

    /// <summary>
    /// Orders rows by the grouped columns level by level. When a column was sorted, that
    /// sort becomes the innermost order so grouping a sorted result keeps the rows sorted
    /// inside each group; sorting a grouped column flips that grouping level instead.
    /// </summary>
    public static List<TableRow> OrderRows(
        IReadOnlyList<TableRow> rows,
        IReadOnlyList<int> groupColumnIndices,
        int sortColumn,
        ListSortDirection sortDirection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(groupColumnIndices);

        List<TableRow> source = rows as List<TableRow> ?? rows.ToList();
        if (groupColumnIndices.Count == 0)
        {
            return source;
        }

        // Sorting by the key (not the row) is both cheaper and a total order, so equal
        // keys stay adjacent and one key can never produce two headers. The shared Core
        // ordering applies the per-level comparers (the grouped column that was sorted
        // flips its level) and the innermost row sort.
        var selectors = groupColumnIndices
            .Select(ResultGridGroupingFactory.CreateGroupKeySelector)
            .ToArray();
        var comparers = groupColumnIndices
            .Select(columnIndex => (IComparer<object?>)ResultGridGroupingFactory.CreateGroupKeyComparer(
                columnIndex == sortColumn ? sortDirection : ListSortDirection.Ascending))
            .ToArray();
        IComparer<TableRow>? innermost = sortColumn >= 0 && !ContainsColumn(groupColumnIndices, sortColumn)
            ? ResultGridGroupingFactory.CreateRowComparer(sortColumn, sortDirection)
            : null;

        return ResultGroupPlan.OrderRows(source, selectors, comparers, innermost, cancellationToken);
    }

    private static bool ContainsColumn(IReadOnlyList<int> columns, int column)
    {
        for (int i = 0; i < columns.Count; i++)
        {
            if (columns[i] == column)
            {
                return true;
            }
        }

        return false;
    }
}
