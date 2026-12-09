using Avalonia.Input;
using Avalonia.Interactivity;
using JustyBase.Common.Models;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

public partial class SchemaSearchView : UserControl, ISchemaSearchViewBridge
{
    private readonly SchemaSearchTreeAdapter _treeAdapter = new();
    private SchemaSearchViewModel? _boundViewModel;

    public SchemaSearchView()
    {
        InitializeComponent();
        SchemaSearchTree.NodeActivated += Dg_NodeActivated;
        AddHandler(KeyDownEvent, OnRootKeyDown, RoutingStrategies.Tunnel);
        this.Initialized += SchemaSearchView_Initialized;
        DataContextChanged += SchemaSearchView_DataContextChanged;
        DetachedFromVisualTree += SchemaSearchView_DetachedFromVisualTree;
    }

    private SchemaSearchViewModel? ViewModel => this.DataContext as SchemaSearchViewModel;

    /// <summary>Ctrl+F focuses the query, Enter/F4 reveals the selection, Esc clears or closes.</summary>
    private void OnRootKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            tb.Focus();
            tb.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Enter or Key.F4)
        {
            if (viewModel.RevealSelectedCommand.CanExecute(null))
            {
                viewModel.RevealSelectedCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.Escape)
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
            {
                // The search box clears its own query through its key binding.
                return;
            }

            if (viewModel.HasSearchText)
            {
                viewModel.ClearSearchCommand.Execute(null);
            }
            else if (viewModel.SelectedSearchItem is not null)
            {
                viewModel.CloseSearchDetailsCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    private async void Dg_NodeActivated(object? sender, EventArgs e)
    {
        if (ViewModel?.SelectedSearchItem is SchemaSearchItem searchItem)
        {
            await ViewModel.DoubleTappedAction(searchItem);
        }
    }

    private async void SchemaSearchView_Initialized(object? sender, System.EventArgs e)
    {
        if (ViewModel is not null)
        {
            bool firstTime = false;
            if (ViewModel.ViewBridge is null)
            {
                firstTime = true;
            }
            BindViewBridge(ViewModel);
            if (firstTime && ViewModel.RefreshStartup)
            {
                await ViewModel.RefreshDbCmd.ExecuteAsync(null);
            }
            else
            {
                ViewModel.TryGoupResults(SchemaSearchViewModel.GIANT_GROUP_LIMIT);
            }
        }
    }

    private void SchemaSearchView_DataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is SchemaSearchViewModel vm)
        {
            BindViewBridge(vm);
            _treeAdapter.Attach(SchemaSearchTree, vm);
        }
        else
        {
            _treeAdapter.Detach();
            UnbindViewBridge();
        }
    }

    private void SchemaSearchView_DetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _treeAdapter.Detach();
        UnbindViewBridge();
    }

    private void BindViewBridge(SchemaSearchViewModel vm)
    {
        if (!ReferenceEquals(_boundViewModel, vm))
        {
            if (_boundViewModel is not null && ReferenceEquals(_boundViewModel.ViewBridge, this))
            {
                _boundViewModel.ViewBridge = null;
            }

            _boundViewModel = vm;
        }

        vm.ViewBridge = this;
    }

    private void UnbindViewBridge()
    {
        if (_boundViewModel is not null && ReferenceEquals(_boundViewModel.ViewBridge, this))
        {
            _boundViewModel.ViewBridge = null;
        }

        _boundViewModel = null;
    }

    public void CollapseAllGroups()
    {
        // Grouping is not used by the flat list.
    }

    public void ExpandAllGroups()
    {
        // Grouping is not used by the flat list.
    }
}
