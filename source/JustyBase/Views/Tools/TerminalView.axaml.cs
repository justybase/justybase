using Avalonia.VisualTree;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

public partial class TerminalView : UserControl
{
    public TerminalView()
    {
        InitializeComponent();
        AttachedToVisualTree += OnAttachedToVisualTree;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (DataContext is TerminalViewModel viewModel)
        {
            _ = viewModel.EnsureStartedAsync();
        }
    }
}
