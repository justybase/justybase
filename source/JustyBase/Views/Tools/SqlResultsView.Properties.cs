using Avalonia.Controls;
using JustyBase.Models;

namespace JustyBase.Views.Tools;

/// <summary>
/// Avalonia properties for SqlResultsView. The [GeneratedStyledProperty] attributes
/// emit the *Property fields and accessors; this partial class keeps the static
/// handlers next to the declarations.
/// </summary>
public sealed partial class SqlResultsView
{
    static SqlResultsView()
    {
        CurrentResultsTableProperty.Changed.AddClassHandler<SqlResultsView>(OnCurrentResultsTableChanged);
    }

    private static void OnCurrentResultsTableChanged(SqlResultsView view, AvaloniaPropertyChangedEventArgs args)
    {
        // Refresh columns when CurrentResultsTable changes (e.g., when data is loaded).
        if (args.NewValue is TableOfSqlResults newTable && newTable.Headers.Count > 0)
        {
            view.ResultGrid.SetTable(newTable);
            if (view.FindControl<AutoCompleteBox>("columnAutoComplet") is { } box)
            {
                box.ItemsSource = newTable.Headers;
            }
        }
    }

    [GeneratedStyledProperty]
    public partial ICommand ShowFlyoutCommand { get; set; }

    [GeneratedStyledProperty]
    public partial ICommand Copy1Command { get; set; }

    [GeneratedStyledProperty]
    public partial TableOfSqlResults CurrentResultsTable { get; set; }

    [GeneratedStyledProperty]
    public partial ICommand ChangeColumVisiblityCommand { get; set; }

    [GeneratedStyledProperty]
    public partial ICommand TriggerSearchTimerCommand { get; set; }

    [GeneratedStyledProperty]
    public partial ICommand GridDoubleClickCommand { get; set; }

    [GeneratedStyledProperty]
    public partial ICommand GridSelectionChangedCommand { get; set; }

    [GeneratedStyledProperty]
    public partial IEnumerable<object> SelectedColumnCells { get; set; }

    [GeneratedStyledProperty]
    public partial string StatsText { get; set; }
}
