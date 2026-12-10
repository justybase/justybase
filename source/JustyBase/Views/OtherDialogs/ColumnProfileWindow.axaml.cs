using JustyBase.ViewModels;

namespace JustyBase.Views.OtherDialogs;

public partial class ColumnProfileWindow : Window
{
    public ColumnProfileWindow()
    {
        InitializeComponent();
    }

    public ColumnProfileWindow(ColumnProfileViewModel viewModel) : this()
    {
        DataContext = viewModel;
        Opened += async (_, _) => await viewModel.LoadAsync();
    }
}
