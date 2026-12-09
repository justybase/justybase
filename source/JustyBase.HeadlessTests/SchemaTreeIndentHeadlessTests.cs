using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Core;
using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.Converters;
using JustyBase.Models.Tools;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.Services;
using JustyBase.ViewModels.Tools;
using JustyBase.Views.Tools;
using Moq;
using System.Collections.ObjectModel;
using System.Reflection;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Both schema trees keep their rows close to the left edge of the narrow tool pane:
/// an 8px per-level indent plus a compact TreeViewItem theme whose chevron container
/// has no left/right reservation beyond the 12px chevron itself. Geometry is asserted
/// on the realized template parts, because the Fluent template binds the chevron margin
/// with StaticResource and a resource-key override alone never reaches it.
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
        var tree = view.FindControl<TreeView>("dbSchemaTree");
        Assert.NotNull(tree);
        Assert.Equal(8.0, FindIndent(tree!));
        Assert.True(tree!.TryFindResource("CompactTreeViewItemTheme", out _));
    });

    [Fact]
    public Task SchemaSearch_UsesCompactIndent() => RunOnUi(() =>
    {
        var view = new SchemaSearchView();
        var tree = view.FindControl<TreeView>("SchemaSearchTree");
        Assert.NotNull(tree);
        Assert.Equal(8.0, FindIndent(tree!));
        Assert.True(tree!.TryFindResource("CompactTreeViewItemTheme", out _));
    });

    [Fact]
    public Task Outline_UsesCompactIndent() => RunOnUi(() =>
    {
        var view = new SqlOutlineView();
        var tree = view.FindControl<TreeView>("OutlineTree");
        Assert.NotNull(tree);
        Assert.Equal(12.0, FindIndent(tree!));
        Assert.True(tree!.TryFindResource("CompactTreeViewItemTheme", out _));
    });

    [Fact]
    public Task SchemaSearch_RowsStartNearLeftEdge() => RunOnUi(() =>
    {
        var view = new SchemaSearchView();
        AddAppResourcesMissingFromTestApp(view, "CloseX", "FilterIcon");

        var tree = view.FindControl<TreeView>("SchemaSearchTree")!;
        tree.ClearValue(TreeView.ItemsSourceProperty);
        var group = new SchemaSearchGroup("Table",
        [
            new SchemaSearchItem { Type = "Table", Name = "DIMACCOUNT", Db = "JUST_DATA" },
            new SchemaSearchItem { Type = "Table", Name = "DIMDATE", Db = "JUST_DATA" },
        ]);
        tree.ItemsSource = new ObservableCollection<SchemaSearchGroup> { group };

        var window = new Window { Width = 420, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        foreach (var item in Items(tree))
        {
            item.IsExpanded = true;
        }
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var items = Items(tree);
        Assert.Equal(3, items.Count);
        AssertCompactGeometry(tree, items[0], items[1]);
    });

    [Fact]
    public Task SchemaTree_RowsStartNearLeftEdge() => RunOnUi(() =>
    {
        var appData = new Mock<IGeneralApplicationData>();
        appData.SetupProperty(x => x.Config, new AppOptions());
        var root = new DbSchemaModel(TypeInDatabaseEnum.Connection, DatabaseTypeEnum.NetezzaSQL, appData.Object)
        {
            Name = "NPS_UBUNTU_PROXMOX",
            ConnectionName = "NPS_UBUNTU_PROXMOX",
        };
        var child = new DbSchemaModel(TypeInDatabaseEnum.dbase, DatabaseTypeEnum.NetezzaSQL, appData.Object)
        {
            Name = "JUST_DATA",
            ConnectionName = "NPS_UBUNTU_PROXMOX",
            Parent = root,
        };
        // Pre-loaded children: expanding must not kick off a real database load.
        MarkChildrenLoaded(root);
        MarkChildrenLoaded(child);
        ((ObservableCollection<DbSchemaModel>)root.LoadedChildren).Add(child);
        root.IsExpanded = true;

        var addConnection = new AddNewConnectionViewModel(
            Mock.Of<IFactory>(),
            appData.Object,
            Mock.Of<IAvaloniaSpecificHelpers>());
        var view = new DbSchemaView(Mock.Of<IAvaloniaSpecificHelpers>(), addConnection);
        AddAppResourcesMissingFromTestApp(view, "AddIcon", "WrenchIcon");

        var tree = view.FindControl<TreeView>("dbSchemaTree")!;
        tree.ClearValue(TreeView.ItemsSourceProperty);
        tree.ItemsSource = new ObservableCollection<DbSchemaModel> { root };

        var window = new Window { Width = 420, Height = 600, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var items = Items(tree);
        Assert.Equal(2, items.Count);
        AssertCompactGeometry(tree, items[0], items[1]);
    });

    private static void AssertCompactGeometry(TreeView tree, TreeViewItem rootItem, TreeViewItem childItem)
    {
        var container = Part<Panel>(rootItem, "PART_ExpandCollapseChevronContainer");
        Assert.NotNull(container);
        Assert.Equal(new Thickness(0, 0, 3, 0), container!.Margin);

        double rootX = PresenterRelX(tree, rootItem);
        double childX = PresenterRelX(tree, childItem);
        // Fluent default: root presenter at 41, one level down at 49 (16px indent + 36px chevron chrome).
        Assert.True(rootX <= 20.0, "Root row content should start within 20px of the tree edge");
        Assert.True(childX <= 28.0, "Child row content should start within 28px of the tree edge");
        Assert.True(Math.Abs(childX - rootX - 8.0) < 0.5, "One tree level should add exactly the 8px indent");
    }

    private static List<TreeViewItem> Items(TreeView tree) =>
        tree.GetVisualDescendants().OfType<TreeViewItem>().ToList();

    private static double PresenterRelX(TreeView tree, TreeViewItem item)
    {
        var presenter = Part<ContentPresenter>(item, "PART_HeaderPresenter");
        Assert.NotNull(presenter);
        return presenter!.TranslatePoint(new Point(0, 0), tree)!.Value.X;
    }

    private static T? Part<T>(TreeViewItem item, string name) where T : Control =>
        item.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static void AddAppResourcesMissingFromTestApp(Control view, params string[] geometryKeys)
    {
        // The headless TestApp does not load App.axaml, which normally provides these.
        view.Resources["databaseIconConverter"] = new DatabaseIconConverter();
        foreach (string key in geometryKeys)
        {
            view.Resources[key] = StreamGeometry.Parse("M0,0 L10,10");
        }
    }

    private static void MarkChildrenLoaded(DbSchemaModel model)
    {
        typeof(DbSchemaModel)
            .GetField("_childrenLoaded", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(model, true);
        // Drop the constructor-seeded loading placeholder: this node pretends to be loaded.
        ((ObservableCollection<DbSchemaModel>)model.LoadedChildren).Clear();
    }

    private static double FindIndent(TreeView tree)
    {
        Assert.True(tree.TryFindResource("TreeViewItemIndent", out object? value));
        return (double)value!;
    }
}
