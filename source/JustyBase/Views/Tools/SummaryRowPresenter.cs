using Avalonia.Collections;
using Avalonia.VisualTree;
using JustyBase.Models;
using JustyBase.Services.DataGrid;

namespace JustyBase.Views.Tools;

/// <summary>
/// Builds and updates summary row UI controls for the DataGrid.
/// Extracted from SqlResultsView to separate control creation from the main view code.
/// </summary>
public sealed class SummaryRowPresenter
{
    private readonly ISummaryRowService _summaryRowService;

    public SummaryRowPresenter(ISummaryRowService summaryRowService)
    {
        _summaryRowService = summaryRowService;
    }

    /// <summary>
    /// Builds summary row cells matching column widths in visual order.
    /// </summary>
    /// <param name="summaryPanel">The StackPanel to populate with summary cells.</param>
    /// <param name="columns">DataGrid columns in their original order.</param>
    /// <param name="table">Current results table for calculations.</param>
    /// <param name="rows">The rows the summaries are calculated over (typically the filtered view).</param>
    /// <param name="columnSummaries">Summary type configuration per column index.</param>
    /// <param name="spacerWidth">Width of the spacer to account for row headers/indentation.</param>
    public void BuildSummaryRow(
        StackPanel summaryPanel,
        IEnumerable<DataGridColumn> columns,
        TableOfSqlResults table,
        IReadOnlyList<TableRow> rows,
        Dictionary<int, ColumnSummaryType> columnSummaries,
        double spacerWidth)
    {
        summaryPanel.Children.Clear();

        if (spacerWidth > 0)
        {
            summaryPanel.Children.Add(new Border { Width = spacerWidth });
        }

        // Build summary cells in visual order (by DisplayIndex)
        var columnsInVisualOrder = columns
            .Select((col, idx) => (Column: col, OriginalIndex: idx))
            .OrderBy(x => x.Column.DisplayIndex)
            .ToList();

        foreach (var (column, originalIndex) in columnsInVisualOrder)
        {
            if (!column.IsVisible)
                continue;

            string value = "";
            string tooltip = "";

            if (columnSummaries.TryGetValue(originalIndex, out var summaryType) && summaryType != ColumnSummaryType.None)
            {
                var summary = _summaryRowService.CalculateSummaryAndTooltip(table, rows, originalIndex, summaryType);
                value = summary.Value;
                tooltip = summary.Tooltip;
            }

            var border = new Border
            {
                Width = column.ActualWidth,
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(4, 2, 4, 2)
            };

            if (!string.IsNullOrEmpty(tooltip))
            {
                ToolTip.SetTip(border, tooltip);
            }

            var textBlock = new TextBlock
            {
                Text = value,
                FontWeight = FontWeight.Bold,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
            };
            textBlock.Classes.Add("SummaryText");

            border.Child = textBlock;
            summaryPanel.Children.Add(border);
        }
    }

    /// <summary>
    /// Updates all visible DataGridRowGroupHeader elements with summary text.
    /// </summary>
    /// <param name="dataGrid">Grid whose realized group headers get the text.</param>
    /// <param name="table">Current results table.</param>
    /// <param name="collectionView">Grid view (kept for API symmetry with the non-plan path).</param>
    /// <param name="columnSummaries">Summary type per column index.</param>
    /// <param name="groupPlan">When present, a top-level group's rows are read from the plan's
    /// known row range instead of <c>group.Items</c>, which holds subgroups (or thousands of
    /// rows) rather than the rows the summary needs.</param>
    public void UpdateGroupHeaderSummaries(
        DataGrid dataGrid,
        TableOfSqlResults table,
        DataGridCollectionView collectionView,
        Dictionary<int, ColumnSummaryType> columnSummaries,
        ResultGridGroupPlan? groupPlan = null)
    {
        if (columnSummaries.Count == 0)
            return;

        var groupHeaders = dataGrid.GetVisualDescendants()
            .OfType<DataGridRowGroupHeader>()
            .ToList();

        foreach (var header in groupHeaders)
        {
            if (header.DataContext is not DataGridCollectionViewGroup group)
            {
                continue;
            }

            // A one-level grouping makes every header a top-level group, so the plan's row
            // range is exactly this header's rows. Deeper groupings keep using the group's own
            // items: there the top-level header holds subgroups, and only bottom-level groups
            // have rows to aggregate.
            string summaryText = groupPlan is { GroupLevels: 1 } &&
                                 groupPlan.TryGetGroupRows(group.Key, out IReadOnlyList<TableRow> groupRows)
                ? _summaryRowService.CalculateGroupSummaryText(table, groupRows, columnSummaries)
                : _summaryRowService.CalculateGroupSummaryText(table, group, columnSummaries);

            var existingSummaryBlock = header.GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(tb => tb.Name == "GroupSummaryText");

            if (existingSummaryBlock != null)
            {
                existingSummaryBlock.Text = summaryText;
            }
            else
            {
                var panel = header.GetVisualDescendants()
                    .OfType<StackPanel>()
                    .FirstOrDefault(p => p.Orientation == Avalonia.Layout.Orientation.Horizontal);

                if (panel != null && !string.IsNullOrEmpty(summaryText))
                {
                    var summaryBlock = new TextBlock
                    {
                        Name = "GroupSummaryText",
                        Text = summaryText,
                        Margin = new Thickness(15, 0, 0, 0),
                        FontWeight = FontWeight.Bold,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                    };
                    summaryBlock.Classes.Add("SummaryText");
                    panel.Children.Add(summaryBlock);
                }
            }
        }
    }
}
