using JustyBase.PluginCommon.Enums;
using JustyBase.ViewModels.Tools;

namespace JustyBase.HeadlessTests;

/// <summary>The long schema context menu is split into named submenus without losing actions.</summary>
public sealed class SchemaContextMenuGroupingTests
{
    [Fact]
    public void TableMenu_IsGroupedAndKeepsEveryAction()
    {
        // The grouping method only needs the command property, so skip the constructor's
        // schema-loading side effects by creating an uninitialized instance.
        var vm = (DbSchemaViewModel)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(DbSchemaViewModel));

        var method = typeof(DbSchemaViewModel).GetMethod(
            "BuildMenuViewModelsFromCatalog",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var items = (List<SchemaMenuItemViewModel>)method.Invoke(vm, [TypeInDatabaseEnum.Table])!;

        var groups = items.Where(item => item.HasChildren).ToList();
        Assert.True(groups.Count >= 6, "menu should be split into several groups");
        Assert.All(groups, item => Assert.Null(item.Command));

        var titles = groups.SelectMany(item => item.Children.Select(child => child.Header)).ToList();
        Assert.Equal(titles.Count, titles.Distinct().Count());
        Assert.Contains("DDL → new tab", titles);
        Assert.Contains("Top 100", titles);
        Assert.Contains("GRANT template", titles);
        Assert.Contains("Show distribution chart", titles);
        Assert.Contains("Import data", titles);
        Assert.Contains("Impact analysis", titles);

        // Drop stays one click away, after the grouped sections.
        Assert.Contains(items, item => item.Header == "Drop object" && item.CommandParameter as string == "DROP");
        Assert.Contains(items, item => item.IsSeparator);
        Assert.Equal(items.Count - 1, items.FindIndex(item => item.Header == "Drop object"));

        var groupHeaders = groups.Select(item => item.Header).ToList();
        Assert.Contains("DDL & scripts", groupHeaders);
        Assert.Contains("Inspect data", groupHeaders);
        Assert.Contains("Table design", groupHeaders);
        Assert.Contains("Distribution & statistics", groupHeaders);
        Assert.Contains("Import / export", groupHeaders);
        Assert.Contains("Dependencies", groupHeaders);
        Assert.DoesNotContain("Drop", groupHeaders);
    }
}
