using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;
using JustyBase.Common.Models;
using JustyBase.GridEngine;
using JustyBase.GridEngine.Avalonia;
using JustyBase.ViewModels.Documents;

namespace JustyBase.Views.Documents;

public partial class HistoryView : UserControl
{
    private static readonly string[] HistoryHeaders =
        ["★", "Date", "Status", "Duration", "Connection", "Database", "SQL"];

    private static readonly TypeCode[] HistoryTypes =
    [
        TypeCode.String, TypeCode.DateTime, TypeCode.String, TypeCode.String,
        TypeCode.String, TypeCode.String, TypeCode.String,
    ];

    private static readonly double[] HistoryColumnWidths = [38, 142, 74, 84, 120, 120, 360];

    private HistoryViewModel? _boundViewModel;
    private bool _rebuildQueued;
    private bool _widthsInitialized;

    public HistoryView()
    {
        InitializeComponent();
        historyGrid.SelectionChanged += HistoryGrid_SelectionChanged;
        historyGrid.CellDoubleTapped += HistoryGrid_CellDoubleTapped;
        historyGrid.SizeChanged += HistoryGrid_SizeChanged;
        DataContextChanged += HistoryView_DataContextChanged;
        AttachedToVisualTree += (_, _) => BindViewModel(DataContext as HistoryViewModel);
        DetachedFromVisualTree += (_, _) => BindViewModel(null);
        textEditor.SyntaxHighlighting = AvaloniaEdit.Highlighting.HighlightingManager.Instance.GetDefinition("SQL");
    }

    private HistoryViewModel? ViewModel => this.DataContext as HistoryViewModel;

    private void HistoryView_DataContextChanged(object? sender, EventArgs e) =>
        BindViewModel(DataContext as HistoryViewModel);

    private void BindViewModel(HistoryViewModel? viewModel)
    {
        if (ReferenceEquals(_boundViewModel, viewModel))
        {
            return;
        }

        if (_boundViewModel is not null)
        {
            _boundViewModel.FilteredHistoryItems.CollectionChanged -= HistoryItems_CollectionChanged;
        }

        _boundViewModel = viewModel;
        _widthsInitialized = false;
        if (_boundViewModel is null)
        {
            historyGrid.Table = null;
            return;
        }

        _boundViewModel.FilteredHistoryItems.CollectionChanged += HistoryItems_CollectionChanged;
        RebuildHistoryTable();
    }

    private void HistoryItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_rebuildQueued)
        {
            return;
        }

        // RefreshFilteredItems clears and refills the collection: coalesce the burst into one table.
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildQueued = false;
            RebuildHistoryTable();
        }, DispatcherPriority.Background);
    }

    private void RebuildHistoryTable()
    {
        if (_boundViewModel is not { } viewModel)
        {
            return;
        }

        var rows = new List<object?[]>(viewModel.FilteredHistoryItems.Count);
        foreach (HistoryEntry entry in viewModel.FilteredHistoryItems)
        {
            rows.Add(
            [
                entry.IsFavorite ? "★" : "☆",
                entry.RunDateTime,
                entry.StatusText,
                entry.DurationText,
                entry.Connection,
                entry.Database,
                entry.SqlShort,
            ]);
        }

        ResultTableData table = ResultTableData.Create(HistoryHeaders, HistoryTypes, rows);
        if (historyGrid.Table is null)
        {
            historyGrid.Table = table;
        }
        else
        {
            historyGrid.UpdateTable(table);
        }

        ApplyInitialWidths();
        SyncSelectionFromViewModel();
    }

    private void HistoryGrid_SizeChanged(object? sender, SizeChangedEventArgs e) => ApplyInitialWidths();

    /// <summary>The history table starts with compact widths; after that the person owns them,
    /// exactly as in the result grid.</summary>
    private void ApplyInitialWidths()
    {
        if (_widthsInitialized || historyGrid.Table is null || historyGrid.Bounds.Width <= 0)
        {
            return;
        }

        double used = 0;
        for (int column = 0; column < HistoryColumnWidths.Length - 1; column++)
        {
            historyGrid.SetColumnWidth(column, HistoryColumnWidths[column]);
            used += historyGrid.ColumnWidth(column);
        }

        // The SQL column takes the room that is left, with a floor that keeps it readable.
        historyGrid.SetColumnWidth(
            HistoryColumnWidths.Length - 1,
            Math.Max(300, historyGrid.Bounds.Width - used - 18));
        _widthsInitialized = true;
    }

    private void SyncSelectionFromViewModel()
    {
        if (_boundViewModel is not { } viewModel)
        {
            return;
        }

        if (viewModel.SelectedItem is null || !viewModel.FilteredHistoryItems.Contains(viewModel.SelectedItem))
        {
            viewModel.SelectedItem = viewModel.FilteredHistoryItems.FirstOrDefault();
        }

        if (viewModel.SelectedItem is not null)
        {
            int source = viewModel.FilteredHistoryItems.IndexOf(viewModel.SelectedItem);
            int row = FindDisplayRow(source);
            if (row >= 0 && historyGrid.Caret.Row != row)
            {
                historyGrid.Choose((row, 0), (row, 0));
            }
        }
    }

    private int FindDisplayRow(int sourceIndex)
    {
        IReadOnlyList<ResultGridRow> rows = historyGrid.ViewRows;
        for (int row = 0; row < rows.Count; row++)
        {
            if (rows[row].SourceIndex == sourceIndex)
            {
                return row;
            }
        }

        return -1;
    }

    private void HistoryGrid_SelectionChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not { } viewModel)
        {
            return;
        }

        int row = historyGrid.Caret.Row;
        if (row < 0 || row >= historyGrid.ViewRows.Count)
        {
            return;
        }

        int source = historyGrid.ViewRows[row].SourceIndex;
        if (source >= 0 && source < viewModel.FilteredHistoryItems.Count)
        {
            viewModel.SelectedItem = viewModel.FilteredHistoryItems[source];
        }
    }

    private void HistoryGrid_CellDoubleTapped(object? sender, CellDoubleTappedEventArgs e)
    {
        if (e.Column == 0)
        {
            ToggleFavorite(e.SourceIndex);
        }
    }

    private void ToggleFavorite(int sourceIndex)
    {
        if (_boundViewModel is not { } viewModel ||
            sourceIndex < 0 || sourceIndex >= viewModel.FilteredHistoryItems.Count)
        {
            return;
        }

        viewModel.ToggleFavoriteEntry(viewModel.FilteredHistoryItems[sourceIndex]);
        RebuildHistoryTable();
    }

    private void RerunMenuItem_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ViewModel?.RerunWithParamsCmd.Execute(null);

    private void ToggleFavoriteMenuItem_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        int row = historyGrid.Caret.Row;
        if (row >= 0 && row < historyGrid.ViewRows.Count)
        {
            ToggleFavorite(historyGrid.ViewRows[row].SourceIndex);
        }
    }

    private void CopyMenuItem_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        historyGrid.CopySelection(includeHeaders: true);
}
