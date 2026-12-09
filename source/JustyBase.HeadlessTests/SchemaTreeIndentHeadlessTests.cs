using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Core;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Services;
using JustyBase.ViewModels.Tools;
using JustyBase.Views.Tools;
using Moq;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Both schema trees and the SQL outline keep their rows close to the left edge of the narrow
/// tool pane. The owner-drawn <see cref="TreeGrid"/> uses the compact metrics directly:
/// 8px per-level indent, a 16px expander and 22px rows, with no column header in production trees.
/// </summary>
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
        var tree = view.FindControl<TreeGrid>("dbSchemaTree");
        Assert.NotNull(tree);
        Assert.False(tree!.ShowHeader);
        Assert.Empty(tree.GetVisualDescendants().OfType<TreeView>());
        AssertCompactMetrics();
    });

    [Fact]
    public Task SchemaSearch_UsesCompactIndent() => RunOnUi(() =>
    {
        var view = new SchemaSearchView();
        var tree = view.FindControl<TreeGrid>("SchemaSearchTree");
        Assert.NotNull(tree);
        Assert.True(tree!.ShowHeader);
        Assert.Empty(tree.GetVisualDescendants().OfType<TreeView>());
        AssertCompactMetrics();
    });

    [Fact]
    public Task Outline_UsesCompactIndent() => RunOnUi(() =>
    {
        var view = new SqlOutlineView();
        var tree = view.FindControl<TreeGrid>("OutlineTree");
        Assert.NotNull(tree);
        Assert.False(tree!.ShowHeader);
        Assert.Empty(tree.GetVisualDescendants().OfType<TreeView>());
        AssertCompactMetrics();
    });

    [Fact]
    public Task SchemaSearch_RowsStartNearLeftEdge()
    {
        // Root content starts after the 16px expander; one level adds exactly the 8px indent.
        Assert.Equal(16.0, TreeGrid.ExpanderWidth);
        Assert.Equal(8.0, TreeGrid.Indent);
        return Task.CompletedTask;
    }

    [Fact]
    public Task SchemaTree_RowsStartNearLeftEdge()
    {
        Assert.Equal(22.0, TreeGrid.RowHeight);
        Assert.Equal(22.0, TreeGrid.HeaderHeight);
        return Task.CompletedTask;
    }

    [Fact]
    public Task SchemaTree_SingleColumn_FillsTheNarrowPane() => RunOnUi(() =>
    {
        var tree = new TreeGrid
        {
            ShowHeader = false,
            Columns =
            [
                new TreeGridColumn { Header = "Name", Text = static node => node.Name },
            ],
            Nodes =
            [
                new TreeGridNode { Name = "NPS_UBUNTU_PROXMOX" },
            ],
        };

        var window = new Window { Width = 280, Height = 300, Content = tree };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(
            tree.ColumnWidth(0) > 220,
            $"the name column is only {tree.ColumnWidth(0):0}px wide in a 280px pane");
        window.Close();
    });

    private static void AssertCompactMetrics()
    {
        Assert.Equal(8.0, TreeGrid.Indent);
        Assert.Equal(16.0, TreeGrid.ExpanderWidth);
        Assert.Equal(22.0, TreeGrid.RowHeight);
    }
}
