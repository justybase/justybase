using System.Data.Common;
using CommunityToolkit.Mvvm.Input;

namespace JustyBase.ViewModels.Tools;

/// <summary>
/// Chart and explain-plan-tree entry points of the results view. Snapshots are
/// read through <see cref="CreateResultReader"/> so spilled results chart from
/// the store instead of the visible page; the snapshot is capped before it
/// reaches the chart builder, which samples further if needed.
/// </summary>
public sealed partial class SqlResultsViewModel
{
    private const int ChartSnapshotMaxRows = 5000;

    [RelayCommand]
    private void ShowChart()
    {
        var snapshot = ReadResultSnapshot(ChartSnapshotMaxRows);
        if (snapshot is null)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                "Chart needs a result with at least one row and one numeric column.",
                "Chart");
            return;
        }

        (List<string> headers, List<TypeCode> typeCodes, List<object?[]> rows) = snapshot.Value;
        _activeDocumentManager.OpenChartDocument(Title ?? "result", headers, typeCodes, rows);
    }

    [RelayCommand]
    private void ShowExplainPlanTree()
    {
        var snapshot = ReadResultSnapshot(ChartSnapshotMaxRows);
        if (snapshot is null)
        {
            _messageForUserTools.ShowSimpleMessageBoxInstance(
                "Explain tree needs a result holding EXPLAIN output (run an EXPLAIN query first).",
                "Explain plan tree");
            return;
        }

        List<string> lines = snapshot.Value.Rows
            .Select(row => row.Length > 0 ? row[0]?.ToString() ?? string.Empty : string.Empty)
            .ToList();
        _activeDocumentManager.OpenExplainPlanDocument(lines, Title);
    }

    private (List<string> Headers, List<TypeCode> TypeCodes, List<object?[]> Rows)? ReadResultSnapshot(int maxRows)
    {
        if (HasError || CurrentResultsTable.Headers.Count == 0)
        {
            return null;
        }

        BeginExport();
        try
        {
            using DbDataReader reader = CreateResultReader();
            if (reader.FieldCount == 0)
            {
                return null;
            }

            var headers = new List<string>(reader.FieldCount);
            var typeCodes = new List<TypeCode>(reader.FieldCount);
            for (int i = 0; i < reader.FieldCount; i++)
            {
                headers.Add(reader.GetName(i));
                typeCodes.Add(Type.GetTypeCode(reader.GetFieldType(i)));
            }

            var rows = new List<object?[]>();
            while (rows.Count < maxRows && reader.Read())
            {
                var values = new object?[reader.FieldCount];
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    object? value = reader.GetValue(i);
                    values[i] = value is DBNull ? null : value;
                }

                rows.Add(values);
            }

            return rows.Count == 0 ? null : (headers, typeCodes, rows);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            _messageForUserTools.ShowSimpleMessageBoxInstance(ex.Message, "Chart");
            return null;
        }
        finally
        {
            EndExport();
        }
    }
}
