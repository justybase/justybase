using JustyBase.ViewModels;

namespace JustyBase.Views.OtherDialogs;

public partial class SchemaCompareWindow : Window
{
    public SchemaCompareWindow()
    {
        InitializeComponent();
    }

    public SchemaCompareWindow(SchemaCompareViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseAction = Close;
    }
}
