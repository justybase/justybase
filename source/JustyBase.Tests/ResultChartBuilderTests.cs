using JustyBase.Services.Charts;

namespace JustyBase.Tests;

public sealed class ResultChartBuilderTests
{
    private static IReadOnlyList<object?[]> Rows(params object?[][] rows) => rows;

    [Fact]
    public void Build_DateColumnBecomesCategory_NumericColumnsBecomeSeries()
    {
        var model = ResultChartBuilder.Build(
            ["day", "sales", "cost"],
            [TypeCode.DateTime, TypeCode.Double, TypeCode.Decimal],
            Rows(
                [new DateTime(2026, 1, 1), 10.0, 4m],
                [new DateTime(2026, 1, 2), 12.0, 5m]),
            ResultChartKind.Line);

        Assert.Equal("day", model.CategoryColumnName);
        Assert.Equal(["sales", "cost"], model.Series.Select(static s => s.Name));
        Assert.Equal("2026-01-01 00:00", model.Categories[0]);
        Assert.Equal(12.0, model.Series[0].Values[1]);
    }

    [Fact]
    public void Build_TextCategory_AndNullValuesBecomeGaps()
    {
        var model = ResultChartBuilder.Build(
            ["region", "amount"],
            [TypeCode.String, TypeCode.Int64],
            Rows(
                ["EU", 5L],
                ["US", null],
                ["APAC", 7L]),
            ResultChartKind.Bar);

        Assert.Equal("region", model.CategoryColumnName);
        Assert.Equal(["EU", "US", "APAC"], model.Categories);
        Assert.Null(model.Series[0].Values[1]);
    }

    [Fact]
    public void Build_Pie_KeepsOnlyFirstNumericSeries()
    {
        var model = ResultChartBuilder.Build(
            ["kind", "a", "b"],
            [TypeCode.String, TypeCode.Int32, TypeCode.Int32],
            Rows(["x", 3, 100], ["y", 1, 200]),
            ResultChartKind.Pie);

        var series = Assert.Single(model.Series);
        Assert.Equal("a", series.Name);
    }

    [Fact]
    public void Build_NoNumericColumn_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => ResultChartBuilder.Build(
            ["name"],
            [TypeCode.String],
            Rows(["alpha"], ["beta"])));
    }

    [Fact]
    public void Build_TextNumbers_AreTreatedAsNumericSeries()
    {
        var model = ResultChartBuilder.Build(
            ["label", "amount_text"],
            [TypeCode.String, TypeCode.String],
            Rows(["a", "1.5"], ["b", "2.5"], ["c", "3"]),
            ResultChartKind.Line);

        Assert.Equal("label", model.CategoryColumnName);
        Assert.Equal(2.5, Assert.Single(model.Series).Values[1]);
    }

    [Fact]
    public void Build_SamplesOversizedResults_WithWarning()
    {
        var rows = Enumerable.Range(0, 10)
            .Select(i => new object?[] { i })
            .ToArray();

        var model = ResultChartBuilder.Build(
            ["n"],
            [TypeCode.Int32],
            rows,
            ResultChartKind.Line,
            maxPoints: 3);

        Assert.Equal(3, model.Categories.Count);
        Assert.Equal(["0", "4", "8"], model.Categories);
        Assert.NotNull(model.Warning);
    }

    [Fact]
    public void Build_EmptyRows_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => ResultChartBuilder.Build(
            ["n"],
            [TypeCode.Int32],
            []));
    }
}
