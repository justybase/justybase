using JustyBase.Models;

namespace JustyBase.Services.ResultGrid;

public interface IResultGridStatsService
{
    void ScheduleStatsUpdate(Action updateStatsCallback);

    CellStatsResult CalculateStatsFromRawData(
        IReadOnlyList<(int ColumnIndex, int RowIndex, object? Value, TypeCode TypeCode)> cellData,
        TableOfSqlResults? resultsTable);
}
