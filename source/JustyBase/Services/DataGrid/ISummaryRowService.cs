using Avalonia.Collections;
using JustyBase.Models;

namespace JustyBase.Services.DataGrid;

public interface ISummaryRowService
{
    string CalculateSummaryValue(TableOfSqlResults table, int columnIndex, ColumnSummaryType summaryType);

    /// <summary>
    /// Calculates a summary over an explicit row subset (e.g. the currently
    /// filtered collection view) instead of <see cref="TableOfSqlResults.FilteredRows"/>.
    /// </summary>
    string CalculateSummaryValue(TableOfSqlResults table, IReadOnlyList<TableRow> rows, int columnIndex, ColumnSummaryType summaryType);

    string GetAllStatsTooltip(TableOfSqlResults table, int columnIndex);

    /// <summary>
    /// Builds a stats tooltip over an explicit row subset.
    /// </summary>
    string GetAllStatsTooltip(TableOfSqlResults table, IReadOnlyList<TableRow> rows, int columnIndex);

    (string Value, string Tooltip) CalculateSummaryAndTooltip(
        TableOfSqlResults table,
        IReadOnlyList<TableRow> rows,
        int columnIndex,
        ColumnSummaryType summaryType);

    string CalculateGroupSummaryText(
        TableOfSqlResults table,
        DataGridCollectionViewGroup group,
        Dictionary<int, ColumnSummaryType> columnSummaries);

    /// <summary>
    /// Builds the group-header summary text from a row sequence. Callers that already know a
    /// group's rows (the grouping plan keeps every top-level group's row range) pass them here
    /// instead of letting the summary walk <c>group.Items</c>, which holds subgroups rather than
    /// rows for a group above the bottom level.
    /// </summary>
    string CalculateGroupSummaryText(
        TableOfSqlResults table,
        IEnumerable<TableRow> rows,
        Dictionary<int, ColumnSummaryType> columnSummaries);
}
