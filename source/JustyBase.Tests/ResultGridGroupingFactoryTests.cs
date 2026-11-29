using System.ComponentModel;
using JustyBase.Models;
using JustyBase.Services.ResultGrid;

namespace JustyBase.Tests;

/// <summary>
/// Group keys for the results grid must come from the column value, and NULL must be
/// its own single group. Grouping reads the row through compiled delegates, so the
/// trimmed Windows build cannot lose the column lookup.
/// </summary>
public sealed class ResultGridGroupingFactoryTests
{
    private static TableRow Row(params object?[] fields) => new() { Fields = fields };

    [Fact]
    public void GetGroupKeyValue_ReturnsColumnValue()
    {
        Assert.Equal(2, ResultGridGroupingFactory.GetGroupKeyValue(Row(2, "a"), 0));
        Assert.Equal("a", ResultGridGroupingFactory.GetGroupKeyValue(Row(2, "a"), 1));
    }

    [Fact]
    public void GetGroupKeyValue_MapsNullAndDbNullToSharedSentinel()
    {
        Assert.Same(NullResultGridGroupKey.Instance, ResultGridGroupingFactory.GetGroupKeyValue(Row((object?)null), 0));
        Assert.Same(NullResultGridGroupKey.Instance, ResultGridGroupingFactory.GetGroupKeyValue(Row(DBNull.Value), 0));
        Assert.Equal("<NULL>", NullResultGridGroupKey.Instance.ToString());
    }

    [Fact]
    public void GetGroupKeyValue_OutOfRangeIndex_IsNullGroup()
    {
        Assert.Same(NullResultGridGroupKey.Instance, ResultGridGroupingFactory.GetGroupKeyValue(Row(), 3));
        Assert.Same(NullResultGridGroupKey.Instance, ResultGridGroupingFactory.GetGroupKeyValue(null, 0));
    }

    [Fact]
    public void CreateRowComparer_SortsByColumnValue()
    {
        var comparer = ResultGridGroupingFactory.CreateRowComparer(0, ListSortDirection.Ascending);
        var rows = new[] { Row(3), Row(2), Row(4) };

        var sorted = rows.OrderBy(static row => row, comparer).ToList();

        Assert.Equal([2, 3, 4], sorted.Select(row => (int)row.Fields[0]!));
    }

    [Fact]
    public void CreateRowComparer_Descending_ReversesOrder()
    {
        var comparer = ResultGridGroupingFactory.CreateRowComparer(0, ListSortDirection.Descending);
        var rows = new[] { Row(3), Row(2), Row(4) };

        var sorted = rows.OrderBy(static row => row, comparer).ToList();

        Assert.Equal([4, 3, 2], sorted.Select(row => (int)row.Fields[0]!));
    }

    /// <summary>
    /// Group keys are sorted with a comparer that has to be a total order: two keys that check
    /// out of the value comparer as equal must still be separated. Otherwise equal-but-distinct
    /// keys interleave and the view emits one header per run instead of one per key.
    /// </summary>
    [Fact]
    public void CreateGroupKeyComparer_SeparatesKeysThatCompareEqual()
    {
        IComparer<object> comparer = ResultGridGroupingFactory.CreateGroupKeyComparer();
        object boxedInt = 7;
        object boxedLong = 7L;

        Assert.Equal(0, ResultGridGroupKeySortComparer.Instance.Compare(boxedInt, boxedLong));
        Assert.NotEqual(0, comparer.Compare(boxedInt, boxedLong));
        Assert.Equal(0, comparer.Compare(boxedInt, 7));
    }

    [Fact]
    public void CreateGroupKeyComparer_OrdersValuesConsistently()
    {
        IComparer<object> comparer = ResultGridGroupingFactory.CreateGroupKeyComparer();
        object[] values = [5, 1, 3, 2, 4];
        var sorted = values.OrderBy(static value => value, comparer).ToList();

        Assert.Equal([1, 2, 3, 4, 5], sorted);
        Assert.Equal(
            sorted,
            values.AsEnumerable().Reverse().OrderBy(static value => value, comparer).ToList());
    }

    [Fact]
    public void CreateGroupKeyComparer_Descending_ReversesOrder()
    {
        IComparer<object> comparer = ResultGridGroupingFactory.CreateGroupKeyComparer(ListSortDirection.Descending);
        object[] values = [2, 4, 1, 3];

        Assert.Equal([4, 3, 2, 1], values.OrderBy(static value => value, comparer).ToList());
    }

    [Fact]
    public void CreateGroupKeySelector_MapsNullsOntoTheSharedKey()
    {
        Func<TableRow, object> selector = ResultGridGroupingFactory.CreateGroupKeySelector(1);

        Assert.Same(NullResultGridGroupKey.Instance, selector(Row("a", null)));
        Assert.Same(NullResultGridGroupKey.Instance, selector(Row("a", DBNull.Value)));
        Assert.Equal("b", selector(Row("a", "b")));
    }
}
