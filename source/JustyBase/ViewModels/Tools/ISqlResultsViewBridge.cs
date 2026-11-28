namespace JustyBase.ViewModels.Tools;

public interface ISqlResultsViewBridge
{
    void CollapseAllGroups();

    void ExpandAllGroups();

    void RemoveGroupByColumnName(string columnName);

    void RecalculateSummaryValues();

    /// <summary>
    /// Invalidates cached summary alignment measurements after the data or
    /// column layout changed.
    /// </summary>
    void InvalidateSummaryLayout();

    /// <summary>
    /// Refreshes DataGrid columns after data is loaded. This is needed because DataGrid_Initialized
    /// may be called before data is available, resulting in no columns being created.
    /// </summary>
    void RefreshColumns();

    /// <summary>
    /// Detach DataGrid from the collection view so large result mutations do not layout/bind.
    /// </summary>
    void SuspendGridBinding();

    /// <summary>
    /// Keeps the current selection so <see cref="ResumeGridBinding"/> can rebind the grid to a
    /// different view without the expensive detach/attach cycle.
    /// </summary>
    void PrepareGridBindingSwap();

    /// <summary>
    /// Re-attach DataGrid to the current collection view after bulk load completes.
    /// </summary>
    void ResumeGridBinding(bool clearSelection = false);

    /// <summary>Captures the vertical scroll offset before a virtual layout change.</summary>
    double GetGridVerticalOffset();

    /// <summary>Restores the vertical scroll offset after a virtual layout change.</summary>
    void RestoreGridVerticalOffset(double offset);

    /// <summary>
    /// Switches the grid into/out of flat virtual grouping. While active, the grouping column
    /// is moved to the left edge and frozen so group labels survive horizontal scrolling.
    /// </summary>
    /// <param name="groupColumnIndex">Data column of the outermost grouping level; ignored
    /// when <paramref name="enabled"/> is false.</param>
    /// <param name="labelSample">Widest group label in the layout (<c>NAME = VALUE (count)</c>),
    /// measured to widen the frozen label column so no label is cut off.</param>
    void SetVirtualGroupingMode(bool enabled, int groupColumnIndex = -1, string labelSample = "");
}
