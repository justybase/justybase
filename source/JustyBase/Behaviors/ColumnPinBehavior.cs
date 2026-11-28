using Avalonia.Xaml.Interactivity;

namespace JustyBase.Behaviors;

public sealed partial class ColumnPinBehavior : Behavior<Button>
{
    [GeneratedStyledProperty]
    public partial string ColumnName { get; set; }

    [GeneratedStyledProperty]
    public partial int ColumnIndex { get; set; }

    [GeneratedStyledProperty]
    public partial DataGrid DataGrid { get; set; }

    [GeneratedStyledProperty]
    public partial bool IsPinned { get; set; }

    private readonly Dictionary<string, int> _pinnedColumns = [];

    protected override void OnAttached()
    {
        base.OnAttached();
        if (AssociatedObject != null)
        {
            AssociatedObject.Click += OnPinClick;
            UpdateButtonAppearance();
        }
    }

    protected override void OnDetaching()
    {
        if (AssociatedObject != null)
        {
            AssociatedObject.Click -= OnPinClick;
        }
        base.OnDetaching();
    }

    private void OnPinClick(object? sender, RoutedEventArgs e)
    {
        if (DataGrid == null || string.IsNullOrEmpty(ColumnName))
            return;

        if (IsPinned)
        {
            UnpinColumn();
        }
        else
        {
            PinColumn();
        }

        UpdateButtonAppearance();
    }

    private void PinColumn()
    {
        _pinnedColumns[ColumnName] = DataGrid.FrozenColumnCount;
        var column = DataGrid.Columns[ColumnIndex];
        column.DisplayIndex = _pinnedColumns.Count - 1;

        if (column is DataGridTextColumn textColumn)
        {
            textColumn.FontWeight = FontWeight.UltraBold;
        }

        DataGrid.FrozenColumnCount = _pinnedColumns.Count;
        IsPinned = true;
        RefreshColumnVisibility();
    }

    private void UnpinColumn()
    {
        _pinnedColumns.Remove(ColumnName);
        var column = DataGrid.Columns[ColumnIndex];
        column.DisplayIndex = _pinnedColumns.Count;

        if (column is DataGridTextColumn textColumn)
        {
            textColumn.FontWeight = FontWeight.Normal;
        }

        DataGrid.FrozenColumnCount = _pinnedColumns.Count;
        IsPinned = false;
        RefreshColumnVisibility();
    }

    private void RefreshColumnVisibility()
    {
        DataGrid.Columns[ColumnIndex].IsVisible = false;
        DataGrid.Columns[ColumnIndex].IsVisible = true;
    }

    private void UpdateButtonAppearance()
    {
        if (AssociatedObject == null)
            return;

        var pinnedIcon = AssociatedObject.FindResource("btPinData") as StreamGeometry;
        var unpinnedIcon = AssociatedObject.FindResource("btPinData2") as StreamGeometry;

        AssociatedObject.Content = new PathIcon
        {
            Data = IsPinned ? pinnedIcon : unpinnedIcon
        };
    }
}
