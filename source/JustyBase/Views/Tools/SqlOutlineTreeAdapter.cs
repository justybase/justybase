using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Media;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

/// <summary>
/// Projects the SQL outline's symbols into the owner-drawn <see cref="TreeGrid"/>. Every symbol
/// starts expanded, as the old TreeView did; a symbol's kind selects the cached vector icon.
/// </summary>
public sealed class SqlOutlineTreeAdapter
{
    private readonly Dictionary<SqlOutlineItem, TreeGridNode> _nodes =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, IImage> _icons = new(StringComparer.Ordinal);
    private TreeGrid? _tree;
    private SqlOutlineViewModel? _viewModel;
    private INotifyCollectionChanged? _items;
    private bool _syncing;

    public void Attach(TreeGrid tree, SqlOutlineViewModel viewModel)
    {
        Detach();
        _tree = tree;
        _viewModel = viewModel;

        tree.IconLookup = key => _icons.GetValueOrDefault(key);
        tree.RowTip = static node => (node.Tag as SqlOutlineItem)?.Title;
        tree.Columns =
        [
            new TreeGridColumn { Header = "Outline", Text = static node => node.Name },
            new TreeGridColumn
            {
                Header = "Line",
                Width = 40,
                FontSize = 10,
                Opacity = 0.55,
                RightAligned = true,
                Text = static node => node.Tag is SqlOutlineItem item
                    ? item.Line.ToString(System.Globalization.CultureInfo.CurrentCulture)
                    : string.Empty,
            },
        ];

        tree.SelectionChanged += OnSelectionChanged;
        tree.NodeActivated += OnNodeActivated;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _items = viewModel.Items as INotifyCollectionChanged;
        if (_items is not null)
        {
            _items.CollectionChanged += OnItemsChanged;
        }

        Rebuild();
    }

    public void Detach()
    {
        if (_tree is not null)
        {
            _tree.SelectionChanged -= OnSelectionChanged;
            _tree.NodeActivated -= OnNodeActivated;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (_items is not null)
        {
            _items.CollectionChanged -= OnItemsChanged;
        }

        _nodes.Clear();
        _icons.Clear();
        _items = null;
        _tree = null;
        _viewModel = null;
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        if (_tree is null || _viewModel is null)
        {
            return;
        }

        _nodes.Clear();
        var nodes = new List<TreeGridNode>(_viewModel.Items.Count);
        foreach (SqlOutlineItem item in _viewModel.Items)
        {
            nodes.Add(Node(item));
        }

        _tree.Nodes = nodes;
        SelectFromViewModel();
    }

    private TreeGridNode Node(SqlOutlineItem item)
    {
        EnsureIcon(item);
        var node = new TreeGridNode
        {
            Name = item.Title,
            IconKey = item.Kind,
            Tag = item,
            IsExpanded = true,
        };
        _nodes[item] = node;
        foreach (SqlOutlineItem child in item.Children)
        {
            node.Children.Add(Node(child));
        }

        return node;
    }

    private void EnsureIcon(SqlOutlineItem item)
    {
        if (_icons.ContainsKey(item.Kind))
        {
            return;
        }

        _icons[item.Kind] = new DrawingImage(new GeometryDrawing
        {
            Geometry = item.IconData,
            Brush = item.IconBrush,
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SqlOutlineViewModel.SelectedItem))
        {
            SelectFromViewModel();
        }
    }

    private void SelectFromViewModel()
    {
        if (_syncing || _tree is null || _viewModel?.SelectedItem is not { } item ||
            !_nodes.TryGetValue(item, out TreeGridNode? node) ||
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
        if (_syncing || _tree?.SelectedNode?.Tag is not SqlOutlineItem item || _viewModel is null ||
            ReferenceEquals(_viewModel.SelectedItem, item))
        {
            return;
        }

        _syncing = true;
        try
        {
            _viewModel.SelectedItem = item;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnNodeActivated(object? sender, EventArgs e)
    {
        if (_tree?.SelectedNode?.Tag is SqlOutlineItem item && _viewModel is not null)
        {
            _viewModel.NavigateToItem(item, focusEditor: true);
        }
    }
}
