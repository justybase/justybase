using System.IO;
using System.Text.RegularExpressions;

namespace JustyBase.Tests;

/// <summary>
/// Documentation invariants that already drifted once. The README is the first
/// thing a contributor reads, so its pinned dependency versions must match the
/// project files.
/// </summary>
public sealed class DocumentationConsistencyTests
{
    [Fact]
    public void Readme_TreeDataGridVersion_MatchesProjectReference()
    {
        var sourceRoot = TestSourceRoot.Find();
        var repoRoot = Directory.GetParent(sourceRoot)?.FullName;
        Assert.NotNull(repoRoot);

        var projectFile = Path.Combine(sourceRoot, "JustyBase", "JustyBase.csproj");
        var readmeFile = Path.Combine(repoRoot!, "README.md");
        Assert.True(File.Exists(projectFile), $"Missing {projectFile}");
        Assert.True(File.Exists(readmeFile), $"Missing {readmeFile}");

        var projectText = File.ReadAllText(projectFile);
        var match = Regex.Match(
            projectText,
            "<PackageReference Include=\"TreeDataGrid.Core\" Version=\"(?<version>[^\"]+)\"",
            RegexOptions.CultureInvariant);
        Assert.True(match.Success, "TreeDataGrid.Core PackageReference not found.");

        var version = match.Groups["version"].Value;
        var readme = File.ReadAllText(readmeFile);

        Assert.Contains($"TreeDataGrid {version}", readme, StringComparison.Ordinal);
        Assert.Contains($"NuGet {version}", readme, StringComparison.Ordinal);
    }
}
