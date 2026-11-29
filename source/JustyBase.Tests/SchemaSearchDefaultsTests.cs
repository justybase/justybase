namespace JustyBase.Tests;

/// <summary>
/// Schema search groups start collapsed so a wide search result does not flood the tool;
/// its rows also share the compact sizing used by the result grid.
/// </summary>
public sealed class SchemaSearchDefaultsTests
{
    [Fact]
    public void Groups_AreCollapsedByDefault()
    {
        string xaml = File.ReadAllText(SchemaSearchViewPath());
        Assert.Contains("IsExpanded\" Value=\"False\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("IsExpanded\" Value=\"True\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_UseCompactSizingConsistentWithResultGrid()
    {
        string xaml = File.ReadAllText(SchemaSearchViewPath());
        Assert.Contains("FontSize=\"12\"", xaml, StringComparison.Ordinal);
        Assert.Contains("MinHeight=\"22\"", xaml, StringComparison.Ordinal);
    }

    private static string SchemaSearchViewPath() =>
        Path.Combine(
            TestSourceRoot.Find(),
            "JustyBase",
            "Views",
            "Tools",
            "SchemaSearchView.axaml");
}
