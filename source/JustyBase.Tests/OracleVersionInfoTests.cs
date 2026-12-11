using OraclePlugin;

namespace JustyBase.Tests;

public sealed class OracleVersionInfoTests
{
    [Theory]
    [InlineData("23.26.3.0.0", 23, 26)]
    [InlineData("19.0.0.0.0", 19, 0)]
    [InlineData("12.2.0.1.0", 12, 2)]
    [InlineData("12.1.0.2.0", 12, 1)]
    [InlineData("18.0.0.0.0", 18, 0)]
    [InlineData("23", 23, 0)]
    [InlineData("Oracle Database 23ai Enterprise Edition Release 23.0.0.0.0 - Production", 23, 0)]
    public void Parse_ReturnsMajorAndMinor(string version, int major, int minor)
    {
        OracleVersionInfo parsed = OracleVersionInfo.Parse(version);

        Assert.Equal(major, parsed.Major);
        Assert.Equal(minor, parsed.Minor);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-version")]
    [InlineData("Oracle Database")]
    public void Parse_UnknownInputsReturnUnknown(string? version)
    {
        Assert.Equal(OracleVersionInfo.Unknown, OracleVersionInfo.Parse(version));
    }

    [Fact]
    public void DefaultOnNull_GatesAt12R2()
    {
        Assert.False(OracleVersionInfo.Parse("12.1.0.2.0").SupportsDefaultOnNull);
        Assert.True(OracleVersionInfo.Parse("12.2.0.1.0").SupportsDefaultOnNull);
        Assert.True(OracleVersionInfo.Parse("19.0.0.0.0").SupportsDefaultOnNull);
        Assert.True(OracleVersionInfo.Parse("23.26.3.0.0").SupportsDefaultOnNull);
        Assert.False(OracleVersionInfo.Unknown.SupportsDefaultOnNull);
    }

    [Fact]
    public void CancelSql_GatesAt18c()
    {
        Assert.False(OracleVersionInfo.Parse("12.2.0.1.0").SupportsAlterSystemCancelSql);
        Assert.True(OracleVersionInfo.Parse("18.0.0.0.0").SupportsAlterSystemCancelSql);
        Assert.True(OracleVersionInfo.Parse("19.0.0.0.0").SupportsAlterSystemCancelSql);
        Assert.True(OracleVersionInfo.Parse("23.26.3.0.0").SupportsAlterSystemCancelSql);
    }

    [Fact]
    public void BooleanColumns_AndIntersectExcept_GateAt23ai()
    {
        OracleVersionInfo v21 = OracleVersionInfo.Parse("21.0.0.0.0");
        OracleVersionInfo v23 = OracleVersionInfo.Parse("23.26.3.0.0");

        Assert.False(v21.SupportsBooleanColumns);
        Assert.False(v21.SupportsIntersectExcept);
        Assert.True(v23.SupportsBooleanColumns);
        Assert.True(v23.SupportsIntersectExcept);
    }

    [Fact]
    public void IsAtLeast_ComparesNumericallyNotLexicographically()
    {
        // Lexicographically "9..." > "18", numerically 19.0 is at least 18.5 and 9 is not.
        Assert.True(OracleVersionInfo.Parse("19.0.0.0.0").IsAtLeast(18, 5));
        Assert.False(OracleVersionInfo.Parse("9.2.0.0.0").IsAtLeast(18, 0));
        Assert.True(OracleVersionInfo.Parse("18.0.0.0.0").IsAtLeast(18));
    }
}
