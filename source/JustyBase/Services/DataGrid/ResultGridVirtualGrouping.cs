using System.Globalization;
using JustyBase.Models;
using JustyBase.Models.Tools;

namespace JustyBase.Services.DataGrid;

/// <summary>
/// A stateful group index for the flat, TanStack-style virtual grouping mode. It never
/// materializes the group tree in the collection view: it keeps one descriptor per group and
/// answers random access into a <em>virtual</em> flat row sequence (group headers + leaves of
/// expanded groups). The scrollbar sees <see cref="TotalRows"/> rows; the grid only asks for the
/// handful of rows it actually displays.
/// </summary>
public sealed class ResultGridVirtualGrouping
{
    private readonly object _gate = new();
    private readonly IReadOnlyList<int> _levels;
    private readonly Dictionary<TableRow, (GroupNode Node, int RowIndex)> _owners =
        new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<string> _columnNames = [];
    private readonly Dictionary<int, ColumnSummaryType> _summaries = [];
    private TableOfSqlResults? _table;
    private int _summaryVersion;

    private List<TableRow> _allRows = [];
    private List<TableRow> _rows = [];
    private GroupNode? _root;
    private List<Segment> _segments = [];
    private string _longestLabel = string.Empty;

    public ResultGridVirtualGrouping(IReadOnlyList<int> groupColumnIndices)
    {
        if (groupColumnIndices.Count == 0)
        {
            throw new ArgumentException("At least one grouping level is required.", nameof(groupColumnIndices));
        }

        _levels = [.. groupColumnIndices];
    }

    /// <summary>Expanded group paths (root-to-leaf keys). Rebuilds only the virtual layout.</summary>
    public HashSet<string> ExpandedPaths { get; } = new(StringComparer.Ordinal);

    /// <summary>Number of rows in the virtual flat sequence - the value the scrollbar sees.</summary>
    public int TotalRows { get; private set; }

    /// <summary>Total number of leaf rows in the grouped result (independent of expansion).</summary>
    public int LeafCount => _rows.Count;

    /// <summary>Rows in grouping order, used as the virtual view's SourceCollection.</summary>
    public IReadOnlyList<TableRow> OrderedRows => _rows;

    /// <summary>Number of nodes in the cached group index (all groups, visible or not).</summary>
    public int GroupCount { get; private set; }

    /// <summary>
    /// Longest group label in the current layout (<c>NAME = VALUE (count)</c>). The view uses it
    /// to give the frozen label column enough width so a label is never cut off mid-value.
    /// </summary>
    public string LongestLabel => _longestLabel;

    /// <summary>
    /// Data column of the outermost grouping level. The view keeps that column leftmost and
    /// frozen while the flat layout is active, so group labels stay readable during horizontal
    /// scrolling (the same role as TanStack's sticky group cell).
    /// </summary>
    public int FirstLevelColumnIndex => _levels[0];

    /// <summary>
    /// Column headers of the result. Group labels read <c>NAME = VALUE (count)</c>, so the
    /// grouping column's own name is required for every level, not just the outermost one.
    /// </summary>
    public void SetColumnHeaders(IReadOnlyList<string> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        lock (_gate)
        {
            _columnNames = [.. headers];
            if (_root is not null)
            {
                // Labels read NAME = VALUE (count), so the widest label depends on the headers.
                _longestLabel = FindLongestLabel();
            }
        }
    }

    private string GetColumnName(int level)
    {
        if ((uint)level >= (uint)_levels.Count)
        {
            return string.Empty;
        }

        int columnIndex = _levels[level];
        return (uint)columnIndex < (uint)_columnNames.Count ? _columnNames[columnIndex] : string.Empty;
    }

    /// <summary>
    /// Column aggregates shown inside group header rows, the way TanStack renders an aggregated
    /// cell for each grouped column. Recomputes group summaries from the indexed row ranges and
    /// drops every cached text when the configuration changes.
    /// </summary>
    public void SetSummaries(TableOfSqlResults table, IReadOnlyDictionary<int, ColumnSummaryType> summaries)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(summaries);
        lock (_gate)
        {
            _table = table;
            _summaries.Clear();
            foreach (var pair in summaries)
            {
                if (pair.Value != ColumnSummaryType.None)
                {
                    _summaries[pair.Key] = pair.Value;
                }
            }

            _summaryVersion++;
        }
    }

    /// <summary>Index the ordered rows once. Call again only when the filtered/sorted rows change.</summary>
    public void SetRows(IReadOnlyList<TableRow> orderedRows)
    {
        ArgumentNullException.ThrowIfNull(orderedRows);
        lock (_gate)
        {
            _allRows = [.. orderedRows];
            _rows = _allRows;
            _owners.Clear();
            _root = BuildIndex(_rows, _levels, _owners);
            GroupCount = CountNodes(_root);
            _longestLabel = FindLongestLabel();
            RebuildLayout();
        }
    }

    /// <summary>Re-indexes the same ordered rows after a text filter changed the visible set.</summary>
    public void FilterTo(HashSet<TableRow> visible)
    {
        lock (_gate)
        {
            _rows = _allRows.Where(visible.Contains).ToList();
            _owners.Clear();
            _root = BuildIndex(_rows, _levels, _owners);
            GroupCount = CountNodes(_root);
            _longestLabel = FindLongestLabel();
            RebuildLayout();
        }
    }

    /// <summary>Rebuilds only the virtual layout from the cached index.</summary>
    public void RebuildLayout()
    {
        lock (_gate)
        {
            _segments = [];
            int index = 0;
            if (_root is not null)
            {
                foreach (GroupNode child in _root.Children)
                {
                    Append(child, ref index);
                }
            }

            TotalRows = index;
        }
    }

    /// <summary>
    /// Longest rendered group label. Only the widest group is formatted: walking the index and
    /// comparing lengths keeps this cheap even for tens of thousands of groups.
    /// </summary>
    private string FindLongestLabel()
    {
        if (_root is null || _root.Children.Count == 0)
        {
            return string.Empty;
        }

        GroupNode? widest = null;
        int widestScore = -1;
        var pending = new Stack<GroupNode>(_root.Children);
        while (pending.Count > 0)
        {
            GroupNode node = pending.Pop();
            int score = node.Display.Length + CountDigits(node.Count) + GetColumnName(node.Level).Length;
            if (score > widestScore)
            {
                widestScore = score;
                widest = node;
            }

            foreach (GroupNode child in node.Children)
            {
                pending.Push(child);
            }
        }

        if (widest is null || widest.Display.Length == 0)
        {
            return string.Empty;
        }

        string columnName = GetColumnName(widest.Level);
        string count = widest.Count.ToString("N0", CultureInfo.InvariantCulture);
        return columnName.Length == 0
            ? string.Concat(widest.Display, " (", count, ")")
            : string.Concat(columnName, " = ", widest.Display, " (", count, ")");
    }

    private static int CountDigits(int value)
    {
        if (value < 1000)
        {
            return 3;
        }

        int digits = 0;
        for (int remaining = value; remaining > 0; remaining /= 10)
        {
            digits++;
        }

        // The count is rendered with thousands separators.
        return digits + ((digits - 1) / 3);
    }

    /// <summary>Expands or collapses a group path. Returns true when the layout changed.</summary>
    public bool Toggle(string path)
    {
        lock (_gate)
        {
            if (!ExpandedPaths.Remove(path))
            {
                ExpandedPaths.Add(path);
            }

            RebuildLayout();
            return true;
        }
    }

    public bool IsExpanded(string path)
    {
        lock (_gate)
        {
            return ExpandedPaths.Contains(path);
        }
    }

    /// <summary>
    /// Replaces the expansion state and rebuilds the flat layout. Used when an index is rebuilt
    /// (sort, regroup) and the groups the user had opened must stay open.
    /// </summary>
    public void RestoreExpandedPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        lock (_gate)
        {
            ExpandedPaths.Clear();
            foreach (string path in paths)
            {
                ExpandedPaths.Add(path);
            }

            RebuildLayout();
        }
    }

    /// <summary>Random access into the virtual flat sequence; materializes exactly one row.</summary>
    public object? GetAt(int index)
    {
        lock (_gate)
        {
            if ((uint)index >= (uint)TotalRows || _segments.Count == 0)
            {
                return null;
            }

            int low = 0;
            int high = _segments.Count - 1;
            while (low < high)
            {
                int mid = low + ((high - low + 1) >> 1);
                if (_segments[mid].Start <= index)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }

            Segment segment = _segments[low];
            int offset = index - segment.Start;
            return segment.IsHeader
                ? new VirtualGroupHeaderRow(segment.Node.Key, segment.Node.Display, segment.Node.Count,
                    segment.Node.Level, _levels[0], segment.Node.Path, segment.Node.IsExpanded,
                    GetAggregates(segment.Node), GetColumnName(segment.Node.Level))
                : _rows[segment.Node.Start + offset];
        }
    }

    /// <summary>
    /// Aggregated text per summary column for one group, computed over the group's contiguous
    /// row range. Cached on the node per summary configuration so scrolling and re-expanding a
    /// group never re-aggregates its rows. Only materialized group headers (the rows the grid
    /// actually asks for) are aggregated, so a result with thousands of groups pays for the
    /// visible ones.
    /// </summary>
    private IReadOnlyDictionary<int, string>? GetAggregates(GroupNode node)
    {
        if (_summaries.Count == 0 || _table is null)
        {
            return null;
        }

        if (node.SummaryVersion == _summaryVersion && node.Aggregates is not null)
        {
            return node.Aggregates;
        }

        var aggregates = new Dictionary<int, string>(_summaries.Count);
        var range = new ResultGridRowRange(_rows, node.Start, node.Count);
        foreach (var pair in _summaries)
        {
            int columnIndex = pair.Key;
            if ((uint)columnIndex >= (uint)_table.Headers.Count || columnIndex >= _table.TypeCodes.Count)
            {
                continue;
            }

            var stats = new TableRowStats(_table, range, columnIndex);
            string text = FormatAggregate(stats, pair.Value, _table, columnIndex);
            if (text.Length > 0)
            {
                aggregates[columnIndex] = text;
            }
        }

        node.Aggregates = aggregates;
        node.SummaryVersion = _summaryVersion;
        return aggregates;
    }

    /// <summary>Single aggregate value, formatted with the invariant culture like the labels.</summary>
    private static string FormatAggregate(
        TableRowStats stats,
        ColumnSummaryType summaryType,
        TableOfSqlResults table,
        int columnIndex)
    {
        int scale = table.GetNumericScale(columnIndex);
        string format = $"N{(scale <= 0 ? 2 : scale)}";
        CultureInfo culture = CultureInfo.InvariantCulture;
        return summaryType switch
        {
            ColumnSummaryType.Sum => string.Concat("Σ ", stats.Sum.ToString(format, culture)),
            ColumnSummaryType.Count => string.Concat("# ", stats.NotNullCnt.ToString("N0", culture)),
            ColumnSummaryType.Average when stats.NotNullCnt > 0 =>
                string.Concat("Ø ", (stats.Sum / stats.NotNullCnt).ToString(format, culture)),
            ColumnSummaryType.Min when stats.MinOfColumn.HasValue =>
                string.Concat("↓ ", stats.MinOfColumn.Value.ToString(format, culture)),
            ColumnSummaryType.Max when stats.MaxOfColumn.HasValue =>
                string.Concat("↑ ", stats.MaxOfColumn.Value.ToString(format, culture)),
            ColumnSummaryType.Distinct => string.Concat("≠ ", stats.DistinctCnt.ToString("N0", culture)),
            _ => string.Empty
        };
    }

    /// <summary>Reverse lookup for selection/currency. Unreachable (collapsed) rows return -1.</summary>
    public int IndexOf(object? item)
    {
        lock (_gate)
        {
            if (item is not TableRow row || !_owners.TryGetValue(row, out var owner))
            {
                return -1;
            }

            if (!owner.Node.IsExpanded || owner.Node.LeavesStart < 0)
            {
                return -1;
            }

            int index = owner.Node.LeavesStart + (owner.RowIndex - owner.Node.Start);
            return index >= 0 && index < TotalRows ? index : -1;
        }
    }

    public bool Contains(object? item) => IndexOf(item) >= 0;

    /// <summary>Builds a collision-free, type-aware path segment for a group key.</summary>
    public static string PathSegment(object? key)
    {
        if (key is null || key is DBNull)
        {
            return "null";
        }

        return key switch
        {
            string text => "s:" + text,
            int number => "i:" + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            long number => "l:" + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            decimal number => "m:" + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            double number => "d:" + number.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            DateTime date => "t:" + date.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            _ => "o:" + key.ToString()
        };
    }

    private void Append(GroupNode node, ref int index)
    {
        node.IsExpanded = ExpandedPaths.Contains(node.Path);
        node.HeaderStart = index;
        _segments.Add(new Segment(index, IsHeader: true, node));
        index++;

        if (!node.IsExpanded)
        {
            return;
        }

        if (node.Level == _levels.Count - 1 || node.Children.Count == 0)
        {
            node.LeavesStart = index;
            _segments.Add(new Segment(index, IsHeader: false, node));
            index += node.Count;
            return;
        }

        foreach (GroupNode child in node.Children)
        {
            Append(child, ref index);
        }
    }

    private static GroupNode BuildIndex(
        List<TableRow> rows,
        IReadOnlyList<int> levels,
        Dictionary<TableRow, (GroupNode Node, int RowIndex)> owners)
    {
        var root = new GroupNode(null, "", -1, 0);
        var current = new GroupNode[levels.Count];
        var lastKeys = new object?[levels.Count];
        bool hasPrevious = false;

        for (int i = 0; i < rows.Count; i++)
        {
            TableRow row = rows[i];
            int changed = 0;
            if (hasPrevious)
            {
                while (changed < levels.Count &&
                       Equals(lastKeys[changed], ResultGridGroupingFactory.GetGroupKeyValue(row, levels[changed])))
                {
                    changed++;
                }
            }

            GroupNode parent = root;
            for (int level = 0; level < levels.Count; level++)
            {
                object? key = ResultGridGroupingFactory.GetGroupKeyValue(row, levels[level]);
                if (!hasPrevious || level >= changed)
                {
                    string prefix = level == 0 ? string.Empty : current[level - 1]!.Path + "/";
                    var node = new GroupNode(
                        key,
                        key is null or DBNull ? "<NULL>" : key.ToString() ?? string.Empty,
                        level,
                        i)
                    {
                        Path = prefix + PathSegment(key)
                    };
                    parent.Children.Add(node);
                    current[level] = node;
                }

                lastKeys[level] = key;
                parent = current[level]!;
                parent.Count++;
            }

            owners[row] = (current[^1]!, i);
            hasPrevious = true;
        }

        return root;
    }

    private static int CountNodes(GroupNode? node)
    {
        if (node is null)
        {
            return 0;
        }

        int total = node.Level < 0 ? 0 : 1;
        foreach (GroupNode child in node.Children)
        {
            total += CountNodes(child);
        }

        return total;
    }

    private readonly record struct Segment(int Start, bool IsHeader, GroupNode Node);

    private sealed class GroupNode(object? key, string display, int level, int start)
    {
        public object Key { get; } = key ?? NullResultGridGroupKey.Instance;
        public string Display { get; } = display;
        public int Level { get; } = level;
        public int Start { get; } = start;
        public int Count { get; set; }
        public string Path { get; set; } = string.Empty;
        public bool IsExpanded { get; set; }
        public int HeaderStart { get; set; } = -1;
        public int LeavesStart { get; set; } = -1;
        public List<GroupNode> Children { get; } = [];
        public IReadOnlyDictionary<int, string>? Aggregates { get; set; }
        public int SummaryVersion { get; set; } = -1;
    }
}

/// <summary>
/// A synthetic row representing one group header in the virtual flat layout.
/// </summary>
/// <param name="ColumnIndex">Data column that draws the label: always the outermost grouping
/// column, which the view keeps leftmost and frozen (TanStack's sticky group cell). Nesting is
/// conveyed by <paramref name="Level"/>, not by a different column.</param>
/// <param name="Aggregates">Aggregated text per summary column, or null when no column summary
/// is enabled. Rendered in the matching cells of the group row.</param>
/// <param name="ColumnName">Header of the grouping column of this level, used to render the
/// label as <c>NAME = VALUE (count)</c>.</param>
public sealed record VirtualGroupHeaderRow(
    object Key,
    string Display,
    int Count,
    int Level,
    int ColumnIndex,
    string Path,
    bool IsExpanded,
    IReadOnlyDictionary<int, string>? Aggregates = null,
    string ColumnName = "")
{
    /// <summary>Label shown in the group cell: <c>NAME = VALUE (count)</c>.</summary>
    public string Label => ColumnName.Length == 0
        ? string.Concat(Display, " (", Count.ToString("N0", CultureInfo.InvariantCulture), ")")
        : string.Concat(ColumnName, " = ", Display, " (", Count.ToString("N0", CultureInfo.InvariantCulture), ")");

    public override string ToString() => Label;
}
