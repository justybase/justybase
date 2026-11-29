using JustyBase.Models;
using JustyBase.Services.ResultGrid;
using TreeDataGridCore.Models;

namespace JustyBase.Controls.ResultGrid;

/// <summary>
/// One rendered row of the result grid: either a data row (<see cref="TableRow"/>) or a
/// synthetic group header produced by <see cref="ResultGridVirtualGrouping"/>.
/// </summary>
public sealed class ResultGridRow
{
    /// <summary>Neutral row used when a virtual index cannot produce a row.</summary>
    internal static readonly ResultGridRow Placeholder = new(new object(), -1);

    private ResultGridRow(object item, int rowNumber)
    {
        Item = item;
        RowNumber = rowNumber;
        Row = item as TableRow;
        Group = item as VirtualGroupHeaderRow;
    }

    public object Item { get; }

    public TableRow? Row { get; }

    public VirtualGroupHeaderRow? Group { get; }

    public bool IsGroup => Group is not null;

    public int RowNumber { get; }

    public int Level => Group?.Level ?? -1;

    public string GroupPath => Group?.Path ?? string.Empty;

    public string GroupLabel => Group?.Label ?? string.Empty;

    public bool IsExpanded => Group?.IsExpanded ?? false;

    public string Glyph => IsExpanded ? "\u25BE" : "\u25B8";

    /// <summary>Stable identity used by the TreeDataGrid selection model.</summary>
    public static ResultGridRow Data(TableRow row, int rowNumber) => new(row, rowNumber);

    public static ResultGridRow Header(VirtualGroupHeaderRow group, int rowNumber) => new(group, rowNumber);

    public string AggregateText(int columnIndex) =>
        Group?.Aggregates is { } aggregates &&
        aggregates.TryGetValue(columnIndex, out string? text)
            ? text
            : string.Empty;
}
