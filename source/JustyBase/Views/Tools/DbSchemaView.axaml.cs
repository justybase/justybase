using Avalonia.Interactivity;
using JustyBase.Services;
using JustyBase.Services.Database;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

public partial class DbSchemaView : UserControl
{
    private readonly IAvaloniaSpecificHelpers _avaloniaSpecificHelpers;
    private readonly AddNewConnectionViewModel _addNewConnectionViewModel;
    private readonly SchemaTreeAdapter _treeAdapter = new();

    public DbSchemaView(IAvaloniaSpecificHelpers avaloniaSpecificHelpers, AddNewConnectionViewModel addNewConnectionViewModel)
    {
        _avaloniaSpecificHelpers = avaloniaSpecificHelpers;
        _addNewConnectionViewModel = addNewConnectionViewModel;
        InitializeComponent();
        Initialized += DbSchemaView_Initialized;
        DataContextChanged += DbSchemaView_DataContextChanged;
        DetachedFromVisualTree += (_, _) => _treeAdapter.Detach();
        btAddNewConnection.Click += BtAddNewConnection_Click;
        btConnectionsSettings.Click += BtConnectionsSettings_Click;
        cmSchema.Opening += SchemaContextMenu_ContextMenuOpening;
        dbSchemaTree.DoubleTapped += DbSchemaView_DoubleTapped;
        dbSchemaTree.NodeActivated += DbSchemaView_NodeActivated;
    }

    private void DbSchemaView_NodeActivated(object? sender, EventArgs e)
    {
        if (ViewModel?.SelectedSchemaItem is IDatabaseSchemaItem schemaModel)
        {
            IDatabaseSchemaItem.InsertDoubleClicked(schemaModel);
        }
    }

    private async void BtConnectionsSettings_Click(object? sender, RoutedEventArgs e)
    {
        var vmX = _addNewConnectionViewModel;
        vmX.ShowExistings = true;

        var wn = new Window()
        {
            Content = new AddNewConnectionView()
            {
                DataContext = vmX
            },
            Width = 900,
            MinWidth = 680,
            MinHeight = 560,
            SizeToContent = SizeToContent.Height,
            Title = "Connections",
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowActivated = true,
            ShowInTaskbar = true,
            UseLayoutRounding = true,
            CornerRadius = new Avalonia.CornerRadius(5),
            ExtendClientAreaToDecorationsHint = false,
            WindowDecorations = WindowDecorations.Full,
            CanResize = true
        };
        vmX.CloseWindowAction = () => wn.Close();
        wn.KeyDown += Wn_KeyDown;

        if (_avaloniaSpecificHelpers.GetMainWindow() is { } owner)
        {
            await wn.ShowDialog(owner);
        }
        else
        {
            wn.Show();
        }
    }

    public async Task AddNewConnectionWindow()
    {
        var vmX = _addNewConnectionViewModel;
        vmX.ShowExistings = false;

        var wn = new Window()
        {
            Content = new AddNewConnectionView() { DataContext = vmX },
            Width = 900,
            MinWidth = 680,
            MinHeight = 560,
            Title = "Add connection",
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowActivated = true,
            ShowInTaskbar = true,
            UseLayoutRounding = true,
            CornerRadius = new Avalonia.CornerRadius(5),
            ExtendClientAreaToDecorationsHint = false,
            WindowDecorations = WindowDecorations.Full,
            CanResize = true
        };
        vmX.CloseWindowAction = () => wn.Close();
        wn.KeyDown += Wn_KeyDown;

        if (_avaloniaSpecificHelpers.GetMainWindow() is { } owner)
        {
            await wn.ShowDialog(owner);
        }
        else
        {
            wn.Show();
        }
    }
    private async void BtAddNewConnection_Click(object? sender, RoutedEventArgs e)
    {
        await AddNewConnectionWindow();
    }

    private static void Wn_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Escape)
        {
            (sender as Window)?.Close();
        }
    }

    private DbSchemaViewModel? ViewModel => this.DataContext as DbSchemaViewModel;

    private void DbSchemaView_Initialized(object? sender, System.EventArgs e)
    {
        AttachToViewModel();
    }

    private void DbSchemaView_DataContextChanged(object? sender, System.EventArgs e)
    {
        AttachToViewModel();
    }

    private void AttachToViewModel()
    {
        if (ViewModel is not { } viewModel)
        {
            _treeAdapter.Detach();
            return;
        }

        _treeAdapter.Attach(dbSchemaTree, viewModel);
        viewModel.FocusAndBringSelectionIntoView = _treeAdapter.FocusSelection;
    }

    private void DbSchemaView_DoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedSchemaItem is IDatabaseSchemaItem schemaModel)
        {
            IDatabaseSchemaItem.InsertDoubleClicked(schemaModel);
        }
    }

    private void SchemaContextMenu_ContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        this.ViewModel?.PrepareContextMenu(null);
    }
}
