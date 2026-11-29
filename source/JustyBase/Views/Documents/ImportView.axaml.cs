using JustyBase.ViewModels.Documents;
using TreeDataGridCore;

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

        var source = new TreeDataGridCore.FlatTreeDataGridSource<string[]>(vm.PreviewRows);
        for (int index = 0; index < headers.Length; index++)
        {
            int columnIndex = index;
            var column = TreeDataGridCore.Models.ValueColumn<string[], string>.FromDelegate(
                headers[index],
                row => row is null || columnIndex >= row.Length ? string.Empty : row[columnIndex] ?? string.Empty,
                $"import{columnIndex}",
                width: new TreeDataGridCore.GridLength(160));
            source.Columns.Add(column);
        }

        previewGrid.Model = source;
    }
}
