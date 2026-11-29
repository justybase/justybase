using JustyBase.Common.Models;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

public partial class SchemaSearchView : UserControl, ISchemaSearchViewBridge
{
    private SchemaSearchViewModel? _boundViewModel;

    public SchemaSearchView()
    {
        InitializeComponent();
        SchemaSearchTree.SelectionChanged += Dg_SelectionChanged;
        SchemaSearchTree.DoubleTapped += Dg_DoubleTapped;
        this.Initialized += SchemaSearchView_Initialized;
        DataContextChanged += SchemaSearchView_DataContextChanged;
        DetachedFromVisualTree += SchemaSearchView_DetachedFromVisualTree;
    }

    private SchemaSearchViewModel? ViewModel => this.DataContext as SchemaSearchViewModel;
    private async void Dg_DoubleTapped(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ViewModel?.SelectedSearchItem is SchemaSearchItem searchItem)
        {
            await ViewModel.DoubleTappedAction(searchItem);
        }
    }

    private void Dg_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        // Group headers are selectable in a TreeView, so only propagate real result rows
        // to the details pane.
        if (SchemaSearchTree.SelectedItem is not SchemaSearchItem selectedItem)
        {
            viewModel.SelectedSearchItem = null;
            return;
        }

        viewModel.SelectedSearchItem = selectedItem;

        // The details row becomes visible as a result of the selection binding. Defer
        // the scroll until that row has been laid out, otherwise the last clicked row
        // can end up underneath the details panel on the first click.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(SchemaSearchTree.SelectedItem, selectedItem))
            {
                SchemaSearchTree.ScrollIntoView(selectedItem);
            }
        }, DispatcherPriority.Loaded);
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
        }
        else
        {
            UnbindViewBridge();
        }
    }

    private void SchemaSearchView_DetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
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
