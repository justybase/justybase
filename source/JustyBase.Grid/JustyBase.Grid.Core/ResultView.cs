using System.Globalization;

namespace JustyBase.GridEngine;

/// <summary>The view state one result grid carries over a table: search, per-column distinct
/// filters, the header sort, grouping levels with their expansion, and the aggregates the
/// summary row and group rows show.</summary>
public sealed class ResultViewState
{
    public string SearchText { get; set; } = string.Empty;

    /// <summary>Search matches by containment, or by exact value where this is off.</summary>
    public bool ContainsSearch { get; set; } = true;

    /// <summary>Per-column filters over formatted cell texts (<c>NULL</c> for a null); an empty
    /// set filters nothing.</summary>
    public Dictionary<int, HashSet<string>> ColumnFilters { get; } = new();

    public int SortColumn { get; set; } = -1;

    public bool SortDescending { get; set; }

    /// <summary>Grouping columns in level order; each is a table column index.</summary>
    public List<int> GroupColumns { get; } = [];

    /// <summary>Group expansion by flattened path key; a path absent here is collapsed, as
    /// production starts every group closed until the person opens it.</summary>
    public Dictionary<string, bool> Expansion { get; } = new(StringComparer.Ordinal);

    public Dictionary<int, HashSet<ColumnAggregate>> Aggregates { get; } = new();
}

/// <summary>One flattened display row: a leaf of the table, or a group header carrying the
/// <c>NAME = VALUE (count)</c> label and its aggregate texts.</summary>
public sealed class ResultGridRow
{
    public required RowKind Kind { get; init; }

    /// <summary>The leaf's index in the table's rows, -1 on a group header.</summary>
    public int SourceIndex { get; init; } = -1;

    public int Level { get; init; }

    public bool IsGroup => Kind == RowKind.Group;

    /// <summary>The group header's label, <c>NAME = VALUE (count)</c>; empty on a leaf.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>The flattened path key the expansion state is kept by; empty on a leaf.</summary>
    public string GroupKey { get; init; } = string.Empty;

    public bool IsExpanded { get; init; }

    /// <summary>The grouping value a header shows, the shared null for a null group.</summary>
    public object? GroupValue { get; init; }

    /// <summary>The column whose level this header belongs to; -1 on a leaf.</summary>
    public int GroupColumn { get; init; } = -1;

    /// <summary>The leaf's own values in table column order; null on a group header.</summary>
    public object?[]? Values { get; init; }

    /// <summary>Per-column aggregate texts on a group header, null where a column aggregates none.</summary>
    public string?[]? AggregateTexts { get; init; }
}

/// <summary>What one build came to: the flattened rows to show, how many leaves the filters kept,
/// their table indexes, and the summary row's per-column lines (one per aggregate, as the
/// production strip stacks them).</summary>
public sealed record ResultBuildResult(
    List<ResultGridRow> Rows,
    int FilteredCount,
    IReadOnlyList<int> FilteredIndexes,
    IReadOnlyList<string>[] SummaryTexts);

/// <summary>
/// Builds the flattened view a result grid shows: search and distinct-value filters first, then
/// the stable typed sort, then grouping levels as header rows whose collapsed form materializes
/// no leaves. Sorting by a grouped column reverses the group order at its level; a null and a
/// <see cref="DBNull"/> share one <c>&lt;NULL&gt;</c> group.
/// </summary>
public static class ResultViewBuilder
{
    /// <summary>The table row indexes the search and column filters keep, in table order.
    /// <paramref name="excludeFilterColumn"/> drops one column's own filter, as the cascading
    /// distinct-value options require.</summary>
    public static List<int> FilterIndexes(ResultTableData table, ResultViewState state, int excludeFilterColumn = -1)
    {
        var kept = new List<int>(table.RowCount);
        string search = state.SearchText.Trim();
        for (int row = 0; row < table.RowCount; row++)
        {
            if (search.Length > 0 && !MatchesSearch(table, row, search, state.ContainsSearch))
            {
                continue;
            }

            if (!MatchesColumnFilters(table, row, state, excludeFilterColumn))
            {
                continue;
            }

            kept.Add(row);
        }

        return kept;
    }

    /// <summary>Distinct formatted values with their counts over the given rows, the rows' order
    /// left to the caller: the source of a column filter's option list.</summary>
    public static Dictionary<string, int> CountDistinct(ResultTableData table, int column, IEnumerable<int> rows)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        ResultColumn definition = table.Columns[column];
        foreach (int row in rows)
        {
            string text = definition.Format(table.ValueAt(row, column));
            counts[text] = counts.GetValueOrDefault(text) + 1;
        }

        return counts;
    }

    public static ResultBuildResult Build(ResultTableData table, ResultViewState state)
    {
        List<int> filtered = FilterIndexes(table, state);
        List<int> ordered = SortIndexes(table, filtered, state);
        var rows = new List<ResultGridRow>(ordered.Count + 16);
        if (state.GroupColumns.Count == 0)
        {
            foreach (int index in ordered)
            {
                rows.Add(Leaf(table, index));
            }
        }
        else
        {
            Flatten(table, state, ordered, level: 0, parentPath: string.Empty, rows);
        }

        IReadOnlyList<string>[] summaries = SummaryLines(table, ordered, state.Aggregates);
        return new ResultBuildResult(rows, filtered.Count, filtered, summaries);
    }

    private static ResultGridRow Leaf(ResultTableData table, int index) => new()
    {
        Kind = RowKind.Leaf,
        SourceIndex = index,
        Values = table.Rows[index],
    };

    private static void Flatten(
        ResultTableData table,
        ResultViewState state,
        List<int> items,
        int level,
        string parentPath,
        List<ResultGridRow> rows)
    {
        int column = state.GroupColumns[level];
        ResultColumn definition = table.Columns[column];

        var groups = new List<(object? Value, string Key, List<int> Items)>();
        var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (int index in items)
        {
            object? value = table.ValueAt(index, column);
            string key = ResultColumn.IsNull(value) ? "<NULL>" : definition.Format(value);
            if (!byKey.TryGetValue(key, out int at))
            {
                at = groups.Count;
                byKey.Add(key, at);
                groups.Add((value, key, []));
            }

            groups[at].Items.Add(index);
        }

        bool reversed = state.SortColumn == column && state.SortDescending;
        groups.Sort((left, right) =>
        {
            int compared = CompareValues(left.Value, right.Value);
            if (compared == 0)
            {
                compared = string.CompareOrdinal(left.Key, right.Key);
            }

            return reversed ? -compared : compared;
        });

        foreach (var (value, key, groupItems) in groups)
        {
            string path = parentPath.Length == 0 ? $"{column}:{key}" : $"{parentPath}/{column}:{key}";
            bool expanded = state.Expansion.TryGetValue(path, out bool kept) ? kept : false;
            string label = $"{definition.Header.ToUpperInvariant()} = {key} ({groupItems.Count.ToString("N0", CultureInfo.CurrentCulture)})";
            rows.Add(new ResultGridRow
            {
                Kind = RowKind.Group,
                Level = level,
                Label = label,
                GroupKey = path,
                IsExpanded = expanded,
                GroupValue = value,
                GroupColumn = column,
                AggregateTexts = AggregateTexts(table, groupItems, state.Aggregates),
            });

            if (!expanded)
            {
                continue;
            }

            if (level + 1 < state.GroupColumns.Count)
            {
                Flatten(table, state, groupItems, level + 1, path, rows);
            }
            else
            {
                foreach (int index in groupItems)
                {
                    rows.Add(Leaf(table, index));
                }
            }
        }
    }

    private static List<int> SortIndexes(ResultTableData table, List<int> indexes, ResultViewState state)
    {
        if (state.SortColumn < 0 || state.SortColumn >= table.ColumnCount || indexes.Count < 2)
        {
            return indexes;
        }

        int column = state.SortColumn;
        return state.SortDescending
            ? indexes.OrderByDescending(index => index, new ValueAtComparer(table, column)).ToList()
            : indexes.OrderBy(index => index, new ValueAtComparer(table, column)).ToList();
    }

    private sealed class ValueAtComparer(ResultTableData table, int column) : IComparer<int>
    {
        // No index tie-break: the stable OrderBy/OrderByDescending keeps the table order of
        // equal keys in both directions, which a reversed tie-break would undo.
        public int Compare(int left, int right) =>
            CompareValues(table.ValueAt(left, column), table.ValueAt(right, column));
    }

    private static bool MatchesSearch(ResultTableData table, int row, string search, bool contains)
    {
        for (int column = 0; column < table.ColumnCount; column++)
        {
            string text = table.Columns[column].Format(table.ValueAt(row, column));
            if (contains
                ? text.Contains(search, StringComparison.OrdinalIgnoreCase)
                : string.Equals(text, search, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesColumnFilters(ResultTableData table, int row, ResultViewState state, int excludeColumn)
    {
        foreach ((int column, HashSet<string> values) in state.ColumnFilters)
        {
            if (column == excludeColumn || values.Count == 0)
            {
                continue;
            }

            if (column < 0 || column >= table.ColumnCount)
            {
                continue;
            }

            if (!values.Contains(table.Columns[column].Format(table.ValueAt(row, column))))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Per-column aggregate texts over the given rows, in the filter panel's order
    /// (Σ, μ, #, D, min, max), joined with <c>·</c>; null where a column aggregates none or
    /// holds no value an aggregate can read. This is what a group header shows in one line.</summary>
    public static string?[] AggregateTexts(
        ResultTableData table,
        IReadOnlyList<int> rows,
        IReadOnlyDictionary<int, HashSet<ColumnAggregate>> aggregates)
    {
        IReadOnlyList<string>[] lines = AggregateLines(table, rows, aggregates);
        var texts = new string?[table.ColumnCount];
        for (int column = 0; column < table.ColumnCount; column++)
        {
            if (lines[column].Count > 0)
            {
                texts[column] = string.Join(" · ", lines[column]);
            }
        }

        return texts;
    }

    /// <summary>The summary strip's per-column lines: one aggregate per line, the way the
    /// production strip stacks them; empty where a column aggregates none.</summary>
    public static IReadOnlyList<string>[] SummaryLines(
        ResultTableData table,
        IReadOnlyList<int> rows,
        IReadOnlyDictionary<int, HashSet<ColumnAggregate>> aggregates) =>
        AggregateLines(table, rows, aggregates);

    private static IReadOnlyList<string>[] AggregateLines(
        ResultTableData table,
        IReadOnlyList<int> rows,
        IReadOnlyDictionary<int, HashSet<ColumnAggregate>> aggregates)
    {
        var lines = new IReadOnlyList<string>[table.ColumnCount];
        Array.Fill(lines, Array.Empty<string>());
        foreach ((int column, HashSet<ColumnAggregate> wanted) in aggregates)
        {
            if (column < 0 || column >= table.ColumnCount || wanted.Count == 0)
            {
                continue;
            }

            ResultColumn definition = table.Columns[column];
            var parts = new List<string>();
            foreach (ColumnAggregate aggregate in new[]
                     {
                         ColumnAggregate.Sum, ColumnAggregate.Average, ColumnAggregate.Count,
                         ColumnAggregate.Distinct, ColumnAggregate.Min, ColumnAggregate.Max,
                     })
            {
                if (!wanted.Contains(aggregate))
                {
                    continue;
                }

                string? text = aggregate switch
                {
                    ColumnAggregate.Count => rows.Count.ToString("N0", CultureInfo.CurrentCulture),
                    ColumnAggregate.Distinct => CountDistinct(table, column, rows).Count
                        .ToString("N0", CultureInfo.CurrentCulture),
                    ColumnAggregate.Sum => Sum(table, column, rows, definition),
                    ColumnAggregate.Average => Average(table, column, rows, definition),
                    ColumnAggregate.Min => Extreme(table, column, rows, definition, minimum: true),
                    ColumnAggregate.Max => Extreme(table, column, rows, definition, minimum: false),
                    _ => null,
                };
                if (text is not null)
                {
                    string symbol = aggregate switch
                    {
                        ColumnAggregate.Sum => "Σ",
                        ColumnAggregate.Average => "μ",
                        ColumnAggregate.Count => "#",
                        ColumnAggregate.Distinct => "D",
                        ColumnAggregate.Min => "min",
                        _ => "max",
                    };
                    parts.Add($"{symbol} {text}");
                }
            }

            if (parts.Count > 0)
            {
                lines[column] = parts;
            }
        }

        return lines;
    }

    private static string? Sum(ResultTableData table, int column, IEnumerable<int> rows, ResultColumn definition)
    {
        decimal? total = null;
        foreach (int row in rows)
        {
            if (TryDecimal(table.ValueAt(row, column), out decimal value))
            {
                total = (total ?? 0m) + value;
            }
        }

        return total is { } sum ? AggregateNumber(definition, sum) : null;
    }

    /// <summary>An aggregate's number as its column reads: integral columns whole, decimals at
    /// their scale, floating columns through the column's own formatting.</summary>
    private static string AggregateNumber(ResultColumn definition, decimal value) => definition.TypeCode switch
    {
        TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
            TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64
            => value.ToString("N0", CultureInfo.CurrentCulture),
        TypeCode.Double => definition.Format((double)value),
        TypeCode.Single => definition.Format((float)value),
        _ => definition.Format(value),
    };

    private static string? Average(ResultTableData table, int column, IEnumerable<int> rows, ResultColumn definition)
    {
        decimal total = 0;
        int count = 0;
        foreach (int row in rows)
        {
            if (TryDecimal(table.ValueAt(row, column), out decimal value))
            {
                total += value;
                count++;
            }
        }

        return count > 0 ? AggregateNumber(definition, total / count) : null;
    }

    private static string? Extreme(
        ResultTableData table, int column, IEnumerable<int> rows, ResultColumn definition, bool minimum)
    {
        object? best = null;
        foreach (int row in rows)
        {
            object? value = table.ValueAt(row, column);
            if (ResultColumn.IsNull(value))
            {
                continue;
            }

            if (best is null)
            {
                best = value;
                continue;
            }

            int compared = CompareValues(value, best);
            if (minimum ? compared < 0 : compared > 0)
            {
                best = value;
            }
        }

        return best is null ? null : definition.Format(best);
    }

    private static bool TryDecimal(object? value, out decimal result)
    {
        result = 0;
        if (value is null or DBNull)
        {
            return false;
        }

        try
        {
            result = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>Typed cell order: nulls first, booleans false before true, numbers numerically,
    /// dates chronologically, text by case-insensitive words with an ordinal tie-break.</summary>
    public static int CompareValues(object? left, object? right)
    {
        bool leftNull = ResultColumn.IsNull(left);
        bool rightNull = ResultColumn.IsNull(right);
        if (leftNull || rightNull)
        {
            return leftNull == rightNull ? 0 : leftNull ? -1 : 1;
        }

        if (left is bool leftBool && right is bool rightBool)
        {
            return leftBool.CompareTo(rightBool);
        }

        if (IsNumber(left) && IsNumber(right))
        {
            try
            {
                return Convert.ToDecimal(left, CultureInfo.InvariantCulture)
                    .CompareTo(Convert.ToDecimal(right, CultureInfo.InvariantCulture));
            }
            catch (Exception ex) when (ex is OverflowException or FormatException)
            {
                return Convert.ToDouble(left, CultureInfo.InvariantCulture)
                    .CompareTo(Convert.ToDouble(right, CultureInfo.InvariantCulture));
            }
        }

        if (left is string leftText && right is string rightText)
        {
            int compared = string.Compare(leftText, rightText, StringComparison.OrdinalIgnoreCase);
            return compared != 0 ? compared : string.CompareOrdinal(leftText, rightText);
        }

        if (left!.GetType() == right!.GetType() && left is IComparable comparable)
        {
            return comparable.CompareTo(right);
        }

        if (AsDateTime(left) is { } leftDate && AsDateTime(right) is { } rightDate)
        {
            return leftDate.CompareTo(rightDate);
        }

        string leftShown = Convert.ToString(left, CultureInfo.InvariantCulture) ?? string.Empty;
        string rightShown = Convert.ToString(right, CultureInfo.InvariantCulture) ?? string.Empty;
        int insensitive = string.Compare(leftShown, rightShown, StringComparison.OrdinalIgnoreCase);
        return insensitive != 0 ? insensitive : string.CompareOrdinal(leftShown, rightShown);
    }

    private static bool IsNumber(object? value) => value is
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static DateTime? AsDateTime(object? value) => value switch
    {
        DateTime dateTime => dateTime,
        DateOnly dateOnly => dateOnly.ToDateTime(TimeOnly.MinValue),
        DateTimeOffset offset => offset.UtcDateTime,
        _ => null,
    };
}
