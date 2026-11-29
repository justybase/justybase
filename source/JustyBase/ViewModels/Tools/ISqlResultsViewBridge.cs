namespace JustyBase.ViewModels.Tools;

public interface ISqlResultsViewBridge
{
    void CollapseAllGroups();

    void ExpandAllGroups();

    void RemoveGroupByColumnName(string columnName);

    void ClearGrouping();

    void ClearAllFilters();

    void RecalculateSummaryValues();

    /// <summary>
    /// Invalidates cached summary alignment measurements after the data or
    /// column layout changed.
    /// </summary>
    void InvalidateSummaryLayout();

    /// <summary>
    /// Refreshes grid columns after data is loaded. This is needed because the grid may
    /// be initialized before data is available, resulting in no columns being created.
    /// </summary>
    void RefreshColumns();

    /// <summary>
    /// Detach the grid from the row collection so large result mutations do not layout/bind.
    /// </summary>
    void SuspendGridBinding();

    /// <summary>
    /// Keeps the current selection so <see cref="ResumeGridBinding"/> can rebind the grid to a
    /// different view without the expensive detach/attach cycle.
    /// </summary>
    void PrepareGridBindingSwap();

    /// <summary>
    /// Re-attach the grid to the current row collection after a bulk load completes.
    /// </summary>
    void ResumeGridBinding(bool clearSelection = false);

    /// <summary>Captures the vertical scroll offset before a layout change.</summary>
    double GetGridVerticalOffset();

    /// <summary>Restores the vertical scroll offset after a layout change.</summary>
    void RestoreGridVerticalOffset(double offset);

    /// <summary>
    /// Switches the grid into/out of flat virtual grouping. The TreeDataGrid host keeps the
    /// outermost grouping column frozen itself, so the view only forwards the state.
    /// </summary>
    void SetVirtualGroupingMode(bool enabled, int groupColumnIndex = -1, string labelSample = "");

    /// <summary>Moves the find cursor to the next match.</summary>
    int FindNext(string query);

    /// <summary>Moves the find cursor to the previous match.</summary>
    int FindPrevious(string query);

    /// <summary>Re-runs the find query after rows changed.</summary>
    int RefreshFind(string query);

    /// <summary>Copies the selected rectangle with column headers.</summary>
    void CopySelectionWithHeaders();

    /// <summary>Brings a column header into view by name.</summary>
    void ScrollToColumn(string columnName);

    /// <summary>Shows or hides every column from the left column panel.</summary>
    void SetAllColumnsVisible(bool visible);

    /// <summary>Focuses the find text box.</summary>
    void FocusFind();

    /// <summary>Applies the text filter (search box) to the host.</summary>
    void ApplySearch(string text, bool contains);
}
