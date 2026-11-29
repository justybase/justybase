using Avalonia.VisualTree;
using JustyBase.ViewModels;

namespace JustyBase.Views;

public partial class SqlParameterWindow : Window
{
    public SqlParameterWindow()
    {
        InitializeComponent();
        this.DataContextChanged += SqlParameterWindow_DataContextChanged;
        this.Activated += SqlParameterWindow_Activated;
    }

    private void SqlParameterWindow_DataContextChanged(object? sender, EventArgs e)
    {
        if (this.DataContext is SqlParameterViewModel viewModel)
        {
            viewModel.CloseAction = () => this.Close();
        }
    }

    private void SqlParameterWindow_Activated(object? sender, EventArgs e)
    {
        parametersList.Focus();
        parametersList.SelectedIndex = 0;
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                var textBox = parametersList.ContainerFromIndex(0)
                    ?.GetVisualDescendants()
                    .OfType<TextBox>()
                    .FirstOrDefault();
                if (textBox is not null)
                {
                    textBox.Focus();
                    textBox.SelectAll();
                }
            },
            Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void TextBox_Initialized(object? sender, System.EventArgs e)
    {
        if (sender is TextBox textBox)
        {
            textBox.Focus();
            textBox.SelectAll();
        }
    }
}
