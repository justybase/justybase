using System.ComponentModel;
using System.Text;
using JustyBase.Models;
using JustyBase.Models.Tools;
using JustyBase.Services.Results;

namespace JustyBase.ViewModels.Tools;

/// <summary>
/// Grid state the view model still owns: grouping chips, summary selection and the
/// spill-store filter. Rendering, sorting and distinct-value filters belong to the
/// TreeDataGrid host; these methods keep the command surface stable.
/// </summary>
public sealed partial class SqlResultsViewModel
{
    public bool IsVirtualGrouping => GroupedColumns.Count > 0;

    public IReadOnlyList<TableRow> GetVisibleRowsForSummary() =>
        CurrentResultsTable?.FilteredRows ?? [];

    private void DropUnfilteredGroupedView(bool keepLiveView = false)
    {
        // The host rebuilds its flat group layout from the current row collection.
    }

    private void InvalidatePendingGroupPlan()
    {
        // Plans are built synchronously by the host.
    }

    private void RefreshVirtualGroupSummaries()
    {
        // Group-header aggregates are rebuilt by the host after a summary change.
    }

    private List<int> GetActiveGroupColumnIndices()
    {
        if (CurrentResultsTable is null)
        {
            return [];
        }

        var indices = new List<int>(GroupedColumns.Count);
        foreach (string name in GroupedColumns)
        {
            int index = CurrentResultsTable.Headers.IndexOf(name);
            if (index >= 0)
            {
                indices.Add(index);
            }
        }

        return indices;
    }

    public void ToggleGroupByColumn(string columnName)
    {
        if (GroupedColumns.Contains(columnName))
        {
            GroupedColumns.Remove(columnName);
        }
        else
        {
            GroupedColumns.Add(columnName);
        }
    }

    public void MoveGroup(string sourceColName, string targetColName)
    {
        int from = GroupedColumns.IndexOf(sourceColName);
        int to = GroupedColumns.IndexOf(targetColName);
        if (from < 0 || to < 0 || from == to)
        {
            return;
        }

        GroupedColumns.Move(from, to);
    }

    public void ApplyFilterSearch()
    {
        ViewBridge?.ApplySearch(SearchText, contains: true);
        RowsLoadingMessage = $"{CurrentResultsTable?.FilteredRows.Count ?? 0:N0} rows";
    }

    /// <summary>
    /// Applies the text filter to the SQLite spill store. Column-value filters are local to
    /// the visible page until the host exposes them to the spill query.
    /// </summary>
    public void ApplySpillColumnFiltering() => _ = ApplySpillFilterAsync();

    public void SetSingleCellSelectionSummary()
    {
        // The selection status line already reports the cell; no aggregate row is needed.
    }

    private async Task ApplySpillFilterAsync()
    {
        ResultSpillStore? store = _spillStore;
        if (store is null)
        {
            return;
        }

        SpillFilter filter = new(
            string.IsNullOrWhiteSpace(SearchText) ? null : SearchText,
            ContainsSearch: true,
            []);
        string signature = BuildSpillFilterSignature(filter);
        if (string.Equals(signature, _appliedSpillFilterSignature, StringComparison.Ordinal))
        {
            return;
        }

        IReadOnlyList<SpillSortKey> sort = _spillSort;
        int pageSize = SpillPageSize;

        SearchInProgress = true;
        try
        {
            using (await _spillOperationGate.LockAsync())
            {
                int version = Interlocked.Increment(ref _spillOperationVersion);
                if (!ReferenceEquals(store, _spillStore))
                {
                    return;
                }

                (int filtered, IReadOnlyList<object?[]> page) = await Task.Run(() =>
                {
                    int count = store.SetFilter(filter);
                    return (count, store.ReadPage(0, pageSize, sort));
                });

                if (version != Volatile.Read(ref _spillOperationVersion) || !ReferenceEquals(store, _spillStore))
                {
                    return;
                }

                _applyingSpillFilter = true;
                ViewBridge?.SuspendGridBinding();
                try
                {
                    _spillFilter = filter;
                    _appliedSpillFilterSignature = signature;
                    SpillFilteredRows = filtered;
                    ApplySpillPageRows(page, 0);
                    RowsLoadingMessage = BuildSpillStatusMessage();
                    ViewBridge?.RecalculateSummaryValues();
                    RefreshFind();
                    ViewBridge?.InvalidateSummaryLayout();
                }
                finally
                {
                    ViewBridge?.ResumeGridBinding(clearSelection: false);
                    _applyingSpillFilter = false;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            RowsLoadingMessage = $"Filter failed: {ex.Message}";
        }
        finally
        {
            SearchInProgress = false;
            NotifySpillCommands();
        }
    }

    private static string BuildSpillFilterSignature(SpillFilter filter)
    {
        var signature = new StringBuilder();
        signature.Append(filter.ContainsSearch ? '1' : '0')
            .Append('|')
            .Append(filter.SearchText ?? string.Empty);
        return signature.ToString();
    }
}
