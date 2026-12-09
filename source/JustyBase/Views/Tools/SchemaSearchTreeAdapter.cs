using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using JustyBase.Common.Models;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Helpers;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

/// <summary>
/// Drives the schema search's <see cref="TreeGrid"/> from the view model's groups. A group node
/// is reused across searches, so its expanded state survives a new result list, and only the
/// changed group's children are rebuilt.
/// </summary>
public sealed class SchemaSearchTreeAdapter
{
    private static readonly TreeGridColumn[] ColumnsWithoutParent =
    [
        new TreeGridColumn { Header = "Name", Text = static node => node.Name },
        new TreeGridColumn { Header = "Schema", Width = 64, Text = static node => node.Schema },
    ];

    private static readonly TreeGridColumn[] ColumnsWithParent =
    [
        new TreeGridColumn { Header = "Name", Text = static node => node.Name },
        new TreeGridColumn { Header = "Parent", Width = 84, Text = static node => node.Parent },
        new TreeGridColumn { Header = "Schema", Width = 64, Text = static node => node.Schema },
    ];

    private readonly Dictionary<SchemaSearchGroup, TreeGridNode> _groups =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SchemaSearchItem, TreeGridNode> _items =
        new(ReferenceEqualityComparer.Instance);
    private TreeGrid? _tree;
    private SchemaSearchViewModel? _viewModel;
    private bool _syncing;
    private bool _showParent;

    public void Attach(TreeGrid tree, SchemaSearchViewModel viewModel)
    {
        Detach();
        _tree = tree;
        _viewModel = viewModel;

        tree.IconLookup = SchemaIconLookup.Resolve;
        tree.RowTip = static node => (node.Tag as SchemaSearchItem)?.RowTip;
        _showParent = false;
        tree.Columns = ColumnsWithoutParent;

        tree.SelectionChanged += OnSelectionChanged;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.SchemaSearchGroups.CollectionChanged += OnGroupsChanged;
        RebuildGroups();
        SelectFromViewModel();
    }

    public void Detach()
    {
        if (_tree is not null)
        {
            _tree.SelectionChanged -= OnSelectionChanged;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.SchemaSearchGroups.CollectionChanged -= OnGroupsChanged;
        }

        foreach (SchemaSearchGroup group in _groups.Keys)
        {
            group.PropertyChanged -= OnGroupPropertyChanged;
        }

        _groups.Clear();
        _items.Clear();
        _showParent = false;
        _tree = null;
        _viewModel = null;
    }

    /// <summary>Selects the current result and scrolls it clear of the details pane.</summary>
    public void FocusSelection()
    {
        if (_tree is null)
        {
            return;
        }

        _tree.Focus();
        Dispatcher.UIThread.Post(
            () =>
            {
                SelectFromViewModel();
                if (_tree?.SelectedNode is { } node)
                {
                    _tree.ScrollToNode(node);
                }
            },
            DispatcherPriority.Loaded);
    }

    private void OnGroupsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildGroups();

    private void RebuildGroups()
    {
        if (_tree is null || _viewModel is null)
        {
            return;
        }

        UpdateColumns();

        var nodes = new List<TreeGridNode>(_viewModel.SchemaSearchGroups.Count);
        foreach (SchemaSearchGroup group in _viewModel.SchemaSearchGroups)
        {
            nodes.Add(GroupNode(group));
        }

        _tree.Nodes = nodes;
        _tree.ScrollToTop();
    }

    /// <summary>Parent only exists on column rows (the table they belong to); showing the column
    /// for table/view-only results wastes a fixed slice of the narrow pane. The column appears
    /// when the current results contain a parented item and disappears again when they do not.</summary>
    private void UpdateColumns()
    {
        if (_tree is null || _viewModel is null)
        {
            return;
        }

        bool showParent = _viewModel.SchemaSearchGroups.Any(
            static group => group.Items.Any(static item => item.HasParent));
        if (showParent == _showParent)
        {
            return;
        }

        _showParent = showParent;
        _tree.Columns = showParent ? ColumnsWithParent : ColumnsWithoutParent;
    }

    private TreeGridNode GroupNode(SchemaSearchGroup group)
    {
        if (!_groups.TryGetValue(group, out TreeGridNode? node))
        {
            node = new TreeGridNode
            {
                Name = group.Header,
                IconKey = $"type:{group.Type}",
                Emphasized = true,
                Tag = group,
            };
            _groups[group] = node;
            group.PropertyChanged += OnGroupPropertyChanged;
        }

        node.Name = group.Header;
        node.Children.Clear();
        foreach (SchemaSearchItem item in group.Items)
        {
            node.Children.Add(ItemNode(item));
        }

        return node;
    }

    private TreeGridNode ItemNode(SchemaSearchItem item)
    {
        if (_items.TryGetValue(item, out TreeGridNode? node))
        {
            return node;
        }

        node = new TreeGridNode
        {
            Name = item.Name,
            Parent = item.ParentName,
            Schema = item.Schema,
            Comment = item.Desc,
            IconKey = $"type:{item.Type}",
            Tag = item,
        };
        _items[item] = node;
        return node;
    }

    private void OnGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not SchemaSearchGroup group || !_groups.TryGetValue(group, out TreeGridNode? node))
        {
            return;
        }

        node.Name = group.Header;
        node.Children.Clear();
        foreach (SchemaSearchItem item in group.Items)
        {
            node.Children.Add(ItemNode(item));
        }

        UpdateColumns();
        _tree?.Refresh();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SchemaSearchViewModel.SelectedSearchItem))
        {
            SelectFromViewModel();
        }
    }

    private void SelectFromViewModel()
    {
        if (_syncing || _tree is null || _viewModel is null)
        {
            return;
        }

        TreeGridNode? wanted = _viewModel.SelectedSearchItem is { } item &&
                               _items.TryGetValue(item, out TreeGridNode? node)
            ? node
            : null;
        if (ReferenceEquals(_tree.SelectedNode, wanted))
        {
            return;
        }

        _syncing = true;
        try
        {
            _tree.SelectedNode = wanted;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (_syncing || _tree is null || _viewModel is null)
        {
            return;
        }

        SchemaSearchItem? item = _tree.SelectedNode?.Tag as SchemaSearchItem;
        if (ReferenceEquals(_viewModel.SelectedSearchItem, item))
        {
            return;
        }

        _syncing = true;
        try
        {
            _viewModel.SelectedSearchItem = item;
        }
        finally
        {
            _syncing = false;
        }

        if (item is not null)
        {
            // The details row grows after this selection; keep the clicked row above it.
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (_tree?.SelectedNode?.Tag is SchemaSearchItem current && ReferenceEquals(current, item))
                    {
                        _tree.ScrollToNode(_tree.SelectedNode);
                    }
                },
                DispatcherPriority.Loaded);
        }
    }
}
