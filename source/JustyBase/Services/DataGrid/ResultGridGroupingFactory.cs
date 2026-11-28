using System.Collections;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Collections;
using Avalonia.Controls;
using JustyBase.Models;

namespace JustyBase.Services.DataGrid;

/// <summary>
/// Sentinel group key for NULL and <see cref="DBNull"/> cells. A single shared
/// instance keeps every NULL row in one group without depending on
/// <see cref="TableRow.ToString"/>, and labels that group <c>&lt;NULL&gt;</c>.
/// </summary>
public sealed class NullResultGridGroupKey
{
    /// <summary>The single NULL group key.</summary>
    public static NullResultGridGroupKey Instance { get; } = new();

    private NullResultGridGroupKey()
    {
    }

    public override string ToString() => "<NULL>";
}

/// <summary>
/// Compares result-grid group keys. Values compare with <see cref="object.Equals(object)"/>
/// so boxed numbers of the same value share a group; the NULL sentinel compares by identity.
/// </summary>
public sealed class ResultGridGroupKeyComparer : IEqualityComparer<object>
{
    public static ResultGridGroupKeyComparer Instance { get; } = new();

    private ResultGridGroupKeyComparer()
    {
    }

    public new bool Equals(object? x, object? y) => ReferenceEquals(x, y) || (x is not null && x.Equals(y));

    public int GetHashCode(object obj) => obj.GetHashCode();
}

/// <summary>
/// Orders rows for grouping by the grouped column's value.
/// </summary>
/// <remarks>
/// Deliberately independent of <c>TypeCodes</c>: the reported column type and the
/// runtime value can disagree (a provider may hand back an <see cref="int"/> for a
/// column declared as string, or a boxed <see cref="decimal"/> where the type code
/// says <c>Double</c>). A typed cast in that situation throws
/// <see cref="InvalidCastException"/> out of the collection view. NULL and
/// <see cref="DBNull"/> sort first, numbers compare numerically, and everything else
/// falls back to an ordinal/invariant comparison, so a mismatch degrades to a
/// slightly different order instead of a crash.
/// </remarks>
public sealed class ResultGridGroupKeySortComparer : IComparer<object>
{
    public static ResultGridGroupKeySortComparer Instance { get; } = new();

    private ResultGridGroupKeySortComparer()
    {
    }

    public int Compare(object? x, object? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null || x is DBNull)
        {
            return -1;
        }

        if (y is null || y is DBNull)
        {
            return 1;
        }

        if (x.GetType() == y.GetType() && x is IComparable comparable)
        {
            return comparable.CompareTo(y);
        }

        return string.CompareOrdinal(
            Convert.ToString(x, CultureInfo.InvariantCulture),
            Convert.ToString(y, CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// Group description for the result grid. <see cref="PropertyName"/> is the
/// user-visible column header, while <see cref="ColumnIndex"/> remains the stable key
/// used by the grouping panel and toggle logic, so duplicate headers cannot confuse
/// the model and the group header never shows the internal <c>Fields[index]</c> path.
/// </summary>
public sealed class ResultGridGroupDescription : DataGridGroupDescription
{
    public ResultGridGroupDescription(string columnHeader, int columnIndex)
    {
        ArgumentNullException.ThrowIfNull(columnHeader);
        ArgumentOutOfRangeException.ThrowIfNegative(columnIndex);
        ColumnHeader = columnHeader;
        ColumnIndex = columnIndex;
    }

    /// <summary>Header shown as the group label ("NAME = VALUE").</summary>
    public string ColumnHeader { get; }

    /// <summary>Column index the grouping reads, independent of the display header.</summary>
    public int ColumnIndex { get; }

    public override string PropertyName => ColumnHeader;

    public override object GroupKeyFromItem(object item, int level, CultureInfo culture)
        => ResultGridGroupingFactory.GetGroupKeyValue(item as TableRow, ColumnIndex);

#if LOCAL_PRODATAGRID
    // Fork-only fast path (PR #430). Stock ProDataGrid 12.2.0 has no
    // GroupKeyComparer; the default scanning/equality behavior is correct there.
    public override IEqualityComparer<object> GroupKeyComparer => ResultGridGroupKeyComparer.Instance;

    public override bool KeysMatch(object groupKey, object itemKey)
        => ResultGridGroupKeyComparer.Instance.Equals(groupKey, itemKey);
#endif
}

/// <summary>
/// Builds result-grid group and sort descriptions without property-path reflection.
/// </summary>
/// <remarks>
/// <see cref="DataGridPathGroupDescription"/> resolves <c>Fields[index]</c> through
/// <c>TypeHelper</c> property-path reflection and is annotated
/// <see cref="System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute"/>.
/// In the Native AOT Windows build that lookup can be trimmed away: the path returns
/// null, the grid then uses the row itself as the group key, every row collapses into
/// one group and the header shows <see cref="TableRow.EMPTY_NAME_PLACEHOLDED"/>
/// (rendered as <c>&lt;NULL&gt;</c>). The generated description below reads the column
/// through a compiled delegate instead, which trimming cannot break.
/// </remarks>
public static class ResultGridGroupingFactory
{
    /// <summary>
    /// Creates the group description for <paramref name="columnIndex"/>, or null when
    /// the column is outside the table.
    /// </summary>
    public static DataGridGroupDescription? CreateGroupDescription(TableOfSqlResults table, int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= table.Headers.Count)
        {
            return null;
        }

        string header = table.Headers[columnIndex];
        if (string.IsNullOrWhiteSpace(header))
        {
            header = GroupPropertyNameHelper.CreatePropertyName(columnIndex);
        }

        return new ResultGridGroupDescription(header, columnIndex);
    }

    /// <summary>
    /// Creates the sort description used to order the rows before grouping. Rows sort by
    /// the grouped column's runtime value (see <see cref="ResultGridGroupKeySortComparer"/>),
    /// so no reflection and no type-code cast is involved.
    /// </summary>
    public static DataGridSortDescription? CreateSortDescription(TableOfSqlResults table, int columnIndex, ListSortDirection direction)
    {
        if (columnIndex < 0 || columnIndex >= table.Headers.Count)
        {
            return null;
        }

        // The comparer itself is ascending; the direction is applied by the
        // DataGridComparerSortDescription wrapper.
        return DataGridSortDescription.FromComparer(
            new ResultGridRowColumnComparer(columnIndex, descending: false),
            direction);
    }

    /// <summary>Compares two rows by one column's value, honouring the sort direction.</summary>
    public static IComparer<TableRow> CreateRowComparer(int columnIndex, ListSortDirection direction = ListSortDirection.Ascending)
        => new ResultGridRowColumnComparer(columnIndex, direction == ListSortDirection.Descending);

    /// <summary>
    /// Comparer over group keys that is a total order consistent with
    /// <see cref="ResultGridGroupKeyComparer"/>: values that compare equal but are not the same
    /// key (a boxed <see cref="int"/> and a boxed <see cref="long"/> holding the same number, for
    /// example) are still separated deterministically. Without that tie-break the same group key
    /// could appear in several non-adjacent runs, and the view would emit one header per run.
    /// </summary>
    public static IComparer<object> CreateGroupKeyComparer(ListSortDirection direction = ListSortDirection.Ascending)
        => new ResultGridGroupKeyOrderComparer(direction == ListSortDirection.Descending);

    /// <summary>Sort key for one row: the value the grouping uses for <paramref name="columnIndex"/>.</summary>
    public static Func<TableRow, object> CreateGroupKeySelector(int columnIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(columnIndex);
        return row => GetGroupKeyValue(row, columnIndex);
    }

    /// <summary>Non-generic view of <see cref="CreateRowComparer"/> for DataGrid sort descriptions.</summary>
    public static IComparer CreateRowComparerUntyped(int columnIndex, ListSortDirection direction = ListSortDirection.Ascending)
        => new ResultGridRowColumnComparer(columnIndex, direction == ListSortDirection.Descending);

    /// <summary>Compares two rows by one column's value.</summary>
    private sealed class ResultGridRowColumnComparer(int columnIndex, bool descending) : IComparer, IComparer<TableRow>
    {
        public int Compare(TableRow? x, TableRow? y)
        {
            int result = ResultGridGroupKeySortComparer.Instance.Compare(
                GetGroupKeyValue(x, columnIndex),
                GetGroupKeyValue(y, columnIndex));
            return descending ? -result : result;
        }

        public int Compare(object? x, object? y)
        {
            if (x is not TableRow left || y is not TableRow right)
            {
                return 0;
            }

            return Compare(left, right);
        }
    }

    /// <summary>
    /// Total order over group keys, used as the sort key for grouping. Adds a stable
    /// tie-break to <see cref="ResultGridGroupKeySortComparer"/> so equal-but-different
    /// keys never interleave.
    /// </summary>
    private sealed class ResultGridGroupKeyOrderComparer(bool descending) : IComparer<object>
    {
        public int Compare(object? x, object? y)
        {
            int result = ResultGridGroupKeySortComparer.Instance.Compare(x, y);
            if (result == 0 && !ReferenceEquals(x, y) && x is not null && y is not null && !Equals(x, y))
            {
                // Same comparable value, different key identity (int vs long, decimal scale...).
                // Order by runtime type name, then by the invariant text, so the result is total.
                result = string.CompareOrdinal(x.GetType().FullName, y.GetType().FullName);
                if (result == 0)
                {
                    result = string.CompareOrdinal(
                        Convert.ToString(x, CultureInfo.InvariantCulture),
                        Convert.ToString(y, CultureInfo.InvariantCulture));
                }
            }

            return descending ? -result : result;
        }
    }

    /// <summary>Group key for one row, mapping null and <see cref="DBNull"/> onto the shared NULL key.</summary>
    public static object GetGroupKeyValue(TableRow? row, int columnIndex)
    {
        if (row is null || columnIndex < 0 || columnIndex >= row.Fields.Length)
        {
            return NullResultGridGroupKey.Instance;
        }

        object? value = row.Fields[columnIndex];
        return value is null or DBNull ? NullResultGridGroupKey.Instance : value;
    }

    /// <summary>Column index encoded in a group property name (<c>Fields[index]</c>), or -1.</summary>
    public static int ResolveColumnIndex(string? propertyName)
    {
        return GroupPropertyNameHelper.TryExtractColumnIndex(propertyName, out int columnIndex) ? columnIndex : -1;
    }
}
