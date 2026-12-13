using JustyBase.Core.Results;

namespace JustyBase.Models.Tools;

/// <summary>
/// Avalonia facade over the shared <see cref="ResultColumnStatsCalculator"/>: the exact
/// decimal accumulation lives in Core now; this type only contributes the declared
/// <see cref="TypeCode"/> knowledge (numeric-compatible column types) and the
/// <see cref="TableRow"/> row shape.
/// </summary>
public sealed class TableRowStats
{
    public decimal Sum { get; set; }
    public int NotNullCnt { get; set; }
    public int DistinctCnt { get; set; }
    public decimal? MinOfColumn { get; set; } = decimal.MaxValue;
    public decimal? MaxOfColumn { get; set; } = decimal.MinValue;

    public TableRowStats(TableOfSqlResults table, IEnumerable<TableRow> rows, int columnIndex)
    {
        var tpe = table.TypeCodes[columnIndex];
        var coreRows = rows.Select(static row => row.Fields).ToList();
        var stats = ResultColumnStatsCalculator.Compute(coreRows, columnIndex, IsToDecimalCompatibile(tpe));

        Sum = stats.Sum;
        NotNullCnt = stats.NotNullCount;
        DistinctCnt = stats.DistinctCount;
        MinOfColumn = stats.Min;
        MaxOfColumn = stats.Max;
    }

    public static IEnumerable<object?> CurrentColumnCells(IEnumerable<TableRow> rows, int columnIndex)
    {
        foreach (TableRow tableRow in rows)
        {
            yield return tableRow.Fields[columnIndex];
        }
    }

    private readonly HashSet<TypeCode> _decimalCompatibileArray = [ TypeCode.Byte, TypeCode.SByte, TypeCode.UInt16, TypeCode.Int16, TypeCode.Int32, TypeCode.Int64,
                TypeCode.Single, TypeCode.Double, TypeCode.Decimal ];

    private bool IsToDecimalCompatibile(TypeCode tpe)
    {
        return _decimalCompatibileArray.Contains(tpe);
    }
}
