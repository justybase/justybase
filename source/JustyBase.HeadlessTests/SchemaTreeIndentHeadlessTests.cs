using Avalonia;
using Avalonia.Controls;
using JustyBase.Common;
using Avalonia.Headless;
using Dock.Model.Core;
using JustyBase.Common.Contracts;
using JustyBase.Services;
using JustyBase.ViewModels.Tools;
using JustyBase.Views.Tools;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>Both schema trees override the Fluent theme indent so deep trees stay readable.</summary>
public sealed class SchemaTreeIndentHeadlessTests : HeadlessSessionTestBase
{
    [Fact]
    public Task SchemaTree_UsesCompactIndent() => RunOnUi(() =>
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());
        var addConnection = new AddNewConnectionViewModel(
            Mock.Of<IFactory>(),
            appData.Object,
            Mock.Of<IAvaloniaSpecificHelpers>());
        var view = new DbSchemaView(Mock.Of<IAvaloniaSpecificHelpers>(), addConnection);
        var tree = view.FindControl<TreeView>("dbSchemaTree");
        Assert.NotNull(tree);
        Assert.Equal(8.0, FindIndent(tree!));
        Assert.Equal(new Thickness(2, 0, 4, 0), FindChevronMargin(tree!));
    });

    [Fact]
    public Task SchemaSearch_UsesCompactIndent() => RunOnUi(() =>
    {
        var view = new SchemaSearchView();
        var tree = view.FindControl<TreeView>("SchemaSearchTree");
        Assert.NotNull(tree);
        Assert.Equal(8.0, FindIndent(tree!));
        Assert.Equal(new Thickness(2, 0, 4, 0), FindChevronMargin(tree!));
    });

    private static double FindIndent(TreeView tree)
    {
        Assert.True(tree.TryFindResource("TreeViewItemIndent", out object? value));
        return (double)value!;
    }

    private static Thickness FindChevronMargin(TreeView tree)
    {
        Assert.True(tree.TryFindResource("TreeViewItemExpandCollapseChevronMargin", out object? value));
        return (Thickness)value!;
    }
}
