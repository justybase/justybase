using JustyBase.GridEngine;
using JustyBase.ViewModels.Documents;

namespace JustyBase.Views.Documents;

public partial class ImportView : UserControl
{
    public ImportView()
    {
        InitializeComponent();
        this.DataContextChanged += ImportView_DataContextChanged;
    }
    private void ImportView_DataContextChanged(object? sender, System.EventArgs e)
    {
        if (this.DataContext is ImportViewModel vm)
        {
            vm.ActionFromView ??= ActionFromViewBase;
        }
    }

    private void ActionFromViewBase(string[] headers)
    {
        if (this.DataContext is not ImportViewModel vm)
        {
            return;
        }

        var typeCodes = new TypeCode[headers.Length];
        Array.Fill(typeCodes, TypeCode.String);
        var rows = new List<object?[]>(vm.PreviewRows.Count);
        foreach (string[] row in vm.PreviewRows)
        {
            var cells = new object?[headers.Length];
            for (int index = 0; index < headers.Length; index++)
            {
                cells[index] = row is not null && index < row.Length ? row[index] : null;
            }

            rows.Add(cells);
        }

        previewGrid.Table = ResultTableData.Create(headers, typeCodes, rows);
    }
}
