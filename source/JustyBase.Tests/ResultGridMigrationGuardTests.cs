using System.Text.RegularExpressions;

namespace JustyBase.Tests;

/// <summary>
/// Migration guard: every table in the application is hosted by TreeDataGrid. Project files must
/// not reference ProDataGrid or Avalonia's DataGrid package, production sources must not use their
/// controls/types, and the result grid must keep constructing a TreeDataGrid.
/// </summary>
public sealed class ResultGridMigrationGuardTests
{
    private static readonly Regex ForbiddenDataGridUsage = new(
        string.Join(
            "|",
            @"<DataGrid\b",
            @"</DataGrid>",
            @"Avalonia\.Controls\.DataGrid",
            @"ProDataGrid",
            @"DataGridCollectionView",
            @"DataGridPathGroupDescription",
            @"DataGridSortDescription",
            @"DataGridTextColumn",
            @"DataGridTemplateColumn",
            @"DataGridBoundColumn",
            @"DataGridCheckBoxColumn"),
        RegexOptions.Compiled);

    [Fact]
    public void ProjectFiles_DoNotReferenceDataGridPackages()
    {
        string source = TestSourceRoot.Find();
        string repoRoot = Path.GetFullPath(Path.Combine(source, ".."));

        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(repoRoot, "*.*", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file) ||
                !file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) &&
                !file.EndsWith(".props", StringComparison.OrdinalIgnoreCase) &&
                !file.EndsWith(".targets", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string text = File.ReadAllText(file);
            if (text.Contains("ProDataGrid", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Avalonia.Controls.DataGrid", StringComparison.OrdinalIgnoreCase))
            {
                offenders.Add(TestSourceRoot.Rel(repoRoot, file));
            }
        }

        Assert.True(offenders.Count == 0, "DataGrid package references: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ProductionSources_DoNotUseAnyDataGridControl()
    {
        string source = TestSourceRoot.Find();

        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file) ||
                Path.GetFileName(file) == nameof(ResultGridMigrationGuardTests) + ".cs" ||
                !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                !file.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ForbiddenDataGridUsage.IsMatch(File.ReadAllText(file)))
            {
                offenders.Add(TestSourceRoot.Rel(source, file));
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Sources must use TreeDataGrid instead of DataGrid: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ResultGrid_IsHostedByTreeDataGrid()
    {
        string source = TestSourceRoot.Find();
        string app = Path.Combine(source, "JustyBase");

        string project = File.ReadAllText(Path.Combine(app, "JustyBase.csproj"));
        Assert.Contains("TreeDataGrid.Core", project, StringComparison.Ordinal);
        Assert.Contains("TreeDataGrid.Controls.Avalonia", project, StringComparison.Ordinal);

        string host = File.ReadAllText(Path.Combine(app, "Controls", "ResultGrid", "ResultGridControl.cs"));
        Assert.Contains("new TreeDataGrid", host, StringComparison.Ordinal);
        Assert.Contains("FlatTreeDataGridSource<ResultGridRow>", host, StringComparison.Ordinal);

        string styles = File.ReadAllText(Path.Combine(app, "Themes", "ResultGridStyles.axaml"));
        Assert.Contains("TreeDataGrid", styles, StringComparison.Ordinal);
    }

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
        path.Contains($"{Path.DirectorySeparatorChar}publish{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
        path.Contains($"{Path.DirectorySeparatorChar}artifacts{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
        path.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
        path.Contains($"{Path.DirectorySeparatorChar}_gen3{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
}
