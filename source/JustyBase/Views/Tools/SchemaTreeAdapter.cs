using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;
using JustyBase.Helpers;
using JustyBase.Models.Tools;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

/// <summary>
/// Keeps the owner-drawn <see cref="TreeGrid"/> in step with the schema view model: children are
/// built only from what the model has already loaded (the model's seeded "Loading…" child keeps
/// the chevron without connecting), expansion asks the model to load, and the model's selection
/// is mirrored both ways.
/// </summary>
public sealed class SchemaTreeAdapter
{
    private readonly Dictionary<DbSchemaModel, TreeGridNode> _nodes = [];
    private readonly HashSet<DbSchemaModel> _subscribed = [];
    private TreeGrid? _tree;
    private DbSchemaViewModel? _viewModel;
    private bool _syncing;

    public void Attach(TreeGrid tree, DbSchemaViewModel viewModel)
    {
        Detach();
        _tree = tree;
        _viewModel = viewModel;

        tree.IconLookup = SchemaIconLookup.Resolve;
        tree.RowTip = static node => (node.Tag as DbSchemaModel)?.Comment;
        tree.Columns =
        [
            new TreeGridColumn { Header = "Name", Text = static node => node.Name },
            new TreeGridColumn
            {
                Header = "Comment",
                Width = 140,
                FontSize = 10,
                Opacity = 0.65,
                Text = static node => node.Comment,
            },
        ];

        tree.SelectionChanged += OnSelectionChanged;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.SchemaRoots.CollectionChanged += OnRootsChanged;
        RebuildRoots();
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
            _viewModel.SchemaRoots.CollectionChanged -= OnRootsChanged;
        }

        foreach (DbSchemaModel model in _subscribed.ToArray())
        {
            Unsubscribe(model);
        }

        _nodes.Clear();
        _tree = null;
        _viewModel = null;
    }

    /// <summary>Selects the view model's current node and brings it into view, after a reveal.</summary>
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
                _tree?.Focus();
            },
            DispatcherPriority.Loaded);
    }

    private void RebuildRoots()
    {
        if (_tree is null || _viewModel is null)
        {
            return;
        }

        _tree.Nodes = [.. _viewModel.SchemaRoots.Select(NodeFor)];
    }

    private void OnRootsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildRoots();

    private TreeGridNode NodeFor(DbSchemaModel model)
    {
        if (_nodes.TryGetValue(model, out TreeGridNode? existing))
        {
            return existing;
        }

        var node = new TreeGridNode
        {
            Name = model.Name,
            Comment = model.Comment ?? string.Empty,
            IconKey = SchemaIconLookup.KeyFor(model),
            Tag = model,
            IsExpanded = model.IsExpanded,
        };
        node.ExpandedChanged += OnNodeExpandedChanged;
        _nodes[model] = node;
        Subscribe(model);

        foreach (DbSchemaModel child in model.Children)
        {
            node.Children.Add(NodeFor(child));
        }

        return node;
    }

    private void Subscribe(DbSchemaModel model)
    {
        if (!_subscribed.Add(model))
        {
            return;
        }

        model.PropertyChanged += OnModelPropertyChanged;
        model.ChildrenLoaded += OnChildrenLoaded;
    }

    private void Unsubscribe(DbSchemaModel model)
    {
        model.PropertyChanged -= OnModelPropertyChanged;
        model.ChildrenLoaded -= OnChildrenLoaded;
        _subscribed.Remove(model);
        _nodes.Remove(model);
    }

    private void OnNodeExpandedChanged(object? sender, EventArgs e)
    {
        if (_syncing || sender is not TreeGridNode node || node.Tag is not DbSchemaModel model)
        {
            return;
        }

        // Setting the model's flag is what starts the lazy load; the model owns the generation,
        // cancellation and truncation rules.
        if (model.IsExpanded != node.IsExpanded)
        {
            model.IsExpanded = node.IsExpanded;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DbSchemaViewModel.SelectedSchemaItem))
        {
            SelectFromViewModel();
        }
    }

    private void SelectFromViewModel()
    {
        if (_syncing || _tree is null || _viewModel?.SelectedSchemaItem is not { } model)
        {
            return;
        }

        if (!_nodes.TryGetValue(model, out TreeGridNode? node) ||
            ReferenceEquals(_tree.SelectedNode, node))
        {
            return;
        }

        _syncing = true;
        try
        {
            _tree.SelectedNode = node;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (_syncing || _tree?.SelectedNode?.Tag is not DbSchemaModel model || _viewModel is null)
        {
            return;
        }

        if (ReferenceEquals(_viewModel.SelectedSchemaItem, model))
        {
            return;
        }

        _syncing = true;
        try
        {
            _viewModel.SelectedSchemaItem = model;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not DbSchemaModel model || !_nodes.TryGetValue(model, out TreeGridNode? node))
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(DbSchemaModel.IsExpanded) when node.IsExpanded != model.IsExpanded:
                _syncing = true;
                try
                {
                    node.IsExpanded = model.IsExpanded;
                }
                finally
                {
                    _syncing = false;
                }

                _tree?.Refresh();
                break;

            case nameof(DbSchemaModel.Name) when node.Name != model.Name:
                node.Name = model.Name;
                _tree?.Refresh();
                break;
        }
    }

    private void OnChildrenLoaded(object? sender, EventArgs e)
    {
        if (sender is not DbSchemaModel model || !_nodes.TryGetValue(model, out TreeGridNode? node))
        {
            return;
        }

        SyncChildren(model, node);
        _tree?.Refresh();
    }

    private void SyncChildren(DbSchemaModel model, TreeGridNode node)
    {
        var wanted = new HashSet<DbSchemaModel>(model.Children);
        foreach (TreeGridNode child in node.Children)
        {
            if (child.Tag is DbSchemaModel old && !wanted.Contains(old))
            {
                child.ExpandedChanged -= OnNodeExpandedChanged;
                Unsubscribe(old);
            }
        }

        node.Children.Clear();
        foreach (DbSchemaModel child in model.Children)
        {
            node.Children.Add(NodeFor(child));
        }

        if (node.IsExpanded != model.IsExpanded)
        {
            _syncing = true;
            try
            {
                node.IsExpanded = model.IsExpanded;
            }
            finally
            {
                _syncing = false;
            }
        }
    }
}
