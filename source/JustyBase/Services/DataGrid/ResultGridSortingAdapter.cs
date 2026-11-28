using Avalonia.Controls.DataGridSorting;
using JustyBase.Helpers;
using DataGridControl = Avalonia.Controls.DataGrid;

namespace JustyBase.Services.DataGrid;

/// <summary>
/// Keeps the result grid from sorting the collection view itself. Columns created by
/// <see cref="ResultGridColumnFactory"/> carry a <see cref="CustomResultComparer"/> and are
/// sorted by <c>SqlResultsViewModel.ApplyColumnSort</c>, which orders the rows (inside groups
/// when grouping is active) and rebuilds the view. Letting ProDataGrid also write
/// <c>SortDescriptions</c> made every header click sort twice: the grid reset the whole
/// grouped view first, then the view model replaced it.
/// </summary>
/// <remarks>
/// Descriptors whose comparer is not a <see cref="CustomResultComparer"/> fall through to the
/// default behaviour, so any column the view model does not handle keeps working.
/// </remarks>
public sealed class ResultGridSortingAdapter : DataGridSortingAdapter
{
    public ResultGridSortingAdapter(ISortingModel model, Func<IEnumerable<DataGridColumn>> columnProvider)
        : base(model, columnProvider)
    {
    }

    protected override bool TryApplyModelToView(
        IReadOnlyList<SortingDescriptor> descriptors,
        IReadOnlyList<SortingDescriptor> previousDescriptors,
        out bool changed)
    {
        changed = false;
        return descriptors.Count > 0 && descriptors.All(static descriptor => descriptor.Comparer is CustomResultComparer);
    }
}

/// <summary>Creates <see cref="ResultGridSortingAdapter"/> instances for the result grid.</summary>
public sealed class ResultGridSortingAdapterFactory : IDataGridSortingAdapterFactory
{
    public static ResultGridSortingAdapterFactory Instance { get; } = new();

    private ResultGridSortingAdapterFactory()
    {
    }

    public DataGridSortingAdapter Create(DataGridControl grid, ISortingModel model)
        => new ResultGridSortingAdapter(model, () => grid.Columns);
}
