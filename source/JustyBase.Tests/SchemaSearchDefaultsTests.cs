using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;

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
        Assert.False(new TreeGridNode { Name = "Table" }.IsExpanded);
        Assert.Contains(
            "ShowHeader=\"True\"",
            File.ReadAllText(SchemaSearchViewPath()),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_UseCompactSizingConsistentWithResultGrid()
    {
        Assert.Equal(22.0, TreeGrid.RowHeight);
        Assert.Equal(8.0, TreeGrid.Indent);
    }

    private static string SchemaSearchViewPath() =>
        Path.Combine(
            TestSourceRoot.Find(),
            "JustyBase",
            "Views",
            "Tools",
            "SchemaSearchView.axaml");
}
