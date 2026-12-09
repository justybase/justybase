using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Views.Tools;

public partial class SqlDiagnosticsView : UserControl
{
    public SqlDiagnosticsView()
    {
        InitializeComponent();
    }

    private async void OnCopyDiagnostic(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: DiagnosticItem item })
        {
            await CopyTextAsync(item.CopyText);
        }
    }

    private async void OnCopySelectedDiagnostic(object? sender, RoutedEventArgs e) =>
        await CopySelectionOrAllAsync();

    private async void OnDiagnosticsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await CopySelectionOrAllAsync();
        }
    }

    private async Task CopySelectionOrAllAsync()
    {
        if (DataContext is not SqlDiagnosticsViewModel viewModel)
        {
            return;
        }

        DiagnosticItem? selected = this.FindControl<ListBox>("DiagnosticsList")?.SelectedItem as DiagnosticItem;
        string text = selected?.CopyText
            ?? string.Join(Environment.NewLine, viewModel.DiagnosticsCollectionView.Select(static item => item.CopyText));

        await CopyTextAsync(text);
    }

    private async Task CopyTextAsync(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}
