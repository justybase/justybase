using System.IO;

namespace JustyBase.Tests;

/// <summary>
/// Documentation invariants that already drifted once. The README is the first
/// thing a contributor reads, so it must describe the grid renderer the project builds.
/// </summary>
public sealed class DocumentationConsistencyTests
{
    [Fact]
    public void Readme_DescribesTheOwnerDrawnGrid()
    {
        var sourceRoot = TestSourceRoot.Find();
        var repoRoot = Directory.GetParent(sourceRoot)?.FullName;
        Assert.NotNull(repoRoot);

        var projectFile = Path.Combine(sourceRoot, "JustyBase", "JustyBase.csproj");
        var readmeFile = Path.Combine(repoRoot!, "README.md");
        Assert.True(File.Exists(projectFile), $"Missing {projectFile}");
        Assert.True(File.Exists(readmeFile), $"Missing {readmeFile}");

        var projectText = File.ReadAllText(projectFile);
        Assert.DoesNotContain("TreeDataGrid", projectText, StringComparison.Ordinal);
        Assert.Contains("JustyBase.Grid.Avalonia", projectText, StringComparison.Ordinal);

        var readme = File.ReadAllText(readmeFile);
        Assert.Contains("CellGrid", readme, StringComparison.Ordinal);
        Assert.Contains("TreeGrid", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("TreeDataGrid", readme, StringComparison.Ordinal);
    }
}
