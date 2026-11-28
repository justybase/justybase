using Avalonia.Xaml.Interactivity;
using JustyBase.Models;
using JustyBase.Services.DataGrid;
using JustyBase.ViewModels.Tools;

namespace JustyBase.Behaviors;

public sealed class ColumnHeaderContext
{
    public required DataFormat<string> ColumnNameDataFormat { get; init; }
    public required Dictionary<string, int> PinnedColumns { get; init; }
    public required DataGrid DataGrid { get; init; }
    public required IResultGridColumnReorderService ReorderService { get; init; }
    public required StreamGeometry PinIcon { get; init; }
    public required StreamGeometry UnpinIcon { get; init; }
    public SqlResultsViewModel? ViewModel { get; init; }
    public System.Action? RefreshSummaryRowWidths { get; init; }
    public System.Action<bool>? ColumnDragStateChanged { get; init; }
    public int SavedIndex { get; init; }
}

public static class ColumnHeaderFactory
{
    private static readonly HashSet<TypeCode> NumericTypeCodes =
    [
        TypeCode.Byte, TypeCode.SByte, TypeCode.Int16, TypeCode.UInt16,
        TypeCode.Int32, TypeCode.Int64, TypeCode.Single, TypeCode.Double, TypeCode.Decimal
    ];

    public static Grid CreateHeaderControl(TableOfSqlResults table, int index, ColumnHeaderContext ctx)
    {
        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto,Auto")
        };

        var headerText = CreateHeaderTextBlock(table, index, ctx);
        grid.Children.Add(headerText);
        Grid.SetColumn(headerText, 0);

        var pinButton = CreatePinButton(table, index, ctx);
        grid.Children.Add(pinButton);
        Grid.SetColumn(pinButton, 2);

        var summaryButton = CreateSummaryButton(table, index, ctx);
        grid.Children.Add(summaryButton);
        Grid.SetColumn(summaryButton, 3);

        SetupDropHandlers(grid, table, index, ctx);

        return grid;
    }

    private static TextBlock CreateHeaderTextBlock(TableOfSqlResults table, int index, ColumnHeaderContext ctx)
    {
        var tb = new TextBlock
        {
            Text = table.Headers[index],
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Padding = new Thickness(6, 1, 7, 1),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand)
        };

        var behavior = new ColumnHeaderDragBehavior
        {
            ColumnName = table.Headers[index],
            DataFormat = ctx.ColumnNameDataFormat,
            DragStateChanged = ctx.ColumnDragStateChanged
        };

        Interaction.GetBehaviors(tb).Add(behavior);

        return tb;
    }

    private static Button CreatePinButton(TableOfSqlResults table, int index, ColumnHeaderContext ctx)
    {
        var columnName = table.Headers[index];
        bool isPinned = ctx.PinnedColumns.ContainsKey(columnName);

        var col = ctx.DataGrid.Columns[index];
        if (col is DataGridTextColumn textCol)
        {
            textCol.FontWeight = isPinned ? FontWeight.SemiBold : FontWeight.Normal;
        }

        var button = new Button
        {
            Margin = new Thickness(0, 2, 0, 0),
            Padding = new Thickness(0),
            FontSize = 20,
            Background = Brushes.Transparent,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Tag = isPinned ? "Pin+" : "Pin-",
            Content = new PathIcon
            {
                Data = isPinned ? ctx.PinIcon : ctx.UnpinIcon
            }
        };

        button.Click += (_, _) =>
        {
            if (button.Tag is string tag && tag == "Pin+")
            {
                button.Tag = "Pin-";
                button.Content = new PathIcon { Data = ctx.UnpinIcon };
                ctx.PinnedColumns.Remove(columnName);

                var clickCol = ctx.DataGrid.Columns[index];
                clickCol.DisplayIndex = ctx.PinnedColumns.Count;
                if (clickCol is DataGridTextColumn clickTextCol)
                    clickTextCol.FontWeight = FontWeight.Normal;
            }
            else
            {
                button.Tag = "Pin+";
                button.Content = new PathIcon { Data = ctx.PinIcon };
                ctx.PinnedColumns[columnName] = ctx.DataGrid.FrozenColumnCount;

                var clickCol = ctx.DataGrid.Columns[index];
                clickCol.DisplayIndex = ctx.PinnedColumns.Count - 1;
                if (clickCol is DataGridTextColumn clickTextCol)
                    clickTextCol.FontWeight = FontWeight.UltraBold;
            }

            ctx.DataGrid.FrozenColumnCount = ctx.PinnedColumns.Count;
            ctx.DataGrid.Columns[index].IsVisible = false;
            ctx.DataGrid.Columns[index].IsVisible = true;
        };

        return button;
    }

    private static Button CreateSummaryButton(TableOfSqlResults table, int index, ColumnHeaderContext ctx)
    {
        bool isNumeric = NumericTypeCodes.Contains(table.TypeCodes[index]);

        var button = new Button
        {
            Content = new TextBlock
            {
                Text = "Σ",
                FontWeight = FontWeight.Normal,
                FontSize = 18,
                Foreground = Brushes.Gray,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            },
            Margin = new Thickness(0),
            Padding = new Thickness(2, 0, 2, 0),
            Background = Brushes.Transparent,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            [ToolTip.TipProperty] = isNumeric
                ? "Click to add summary (Sum/Count/Avg...)"
                : "Click to add summary (Count/Distinct)"
        };

        var flyout = new MenuFlyout();

        void AddMenuItem(string header, ColumnSummaryType type)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) =>
            {
                ctx.ViewModel?.SetColumnSummary(ctx.SavedIndex, type);
                if (button.Content is TextBlock tb)
                {
                    tb.FontWeight = type == ColumnSummaryType.None ? FontWeight.Normal : FontWeight.Bold;
                    tb.Foreground = type == ColumnSummaryType.None ? Brushes.Gray : Brushes.Green;
                }
            };
            flyout.Items.Add(item);
        }

        if (isNumeric)
        {
            AddMenuItem("Σ Sum", ColumnSummaryType.Sum);
            AddMenuItem("# Count", ColumnSummaryType.Count);
            AddMenuItem("Ø Average", ColumnSummaryType.Average);
            AddMenuItem("↓ Min", ColumnSummaryType.Min);
            AddMenuItem("↑ Max", ColumnSummaryType.Max);
            AddMenuItem("≠ Distinct", ColumnSummaryType.Distinct);
        }
        else
        {
            AddMenuItem("# Count", ColumnSummaryType.Count);
            AddMenuItem("≠ Distinct", ColumnSummaryType.Distinct);
        }

        flyout.Items.Add(new Separator());
        AddMenuItem("✕ None (Remove)", ColumnSummaryType.None);

        button.Flyout = flyout;

        if (ctx.ViewModel?.ColumnSummaries.ContainsKey(ctx.SavedIndex) == true)
        {
            if (button.Content is TextBlock tb)
            {
                tb.FontWeight = FontWeight.Bold;
                tb.Foreground = Brushes.Green;
            }
        }

        return button;
    }

    private static void SetupDropHandlers(Grid grid, TableOfSqlResults table, int index, ColumnHeaderContext ctx)
    {
        DragDrop.SetAllowDrop(grid, true);

        grid.AddHandler(DragDrop.DragOverEvent, (s, e) =>
        {
            if (e.DataTransfer.Contains(ctx.ColumnNameDataFormat))
            {
                e.DragEffects = DragDropEffects.Move;
                e.Handled = true;
            }
        });

        grid.AddHandler(DragDrop.DropEvent, (s, e) =>
        {
            if (e.DataTransfer.TryGetValue(ctx.ColumnNameDataFormat) is string sourceColName)
            {
                var targetHeader = table.Headers[index];
                var sourceCol = ctx.DataGrid.Columns.FirstOrDefault(c => c.Header?.ToString() == sourceColName);
                var targetCol = ctx.DataGrid.Columns.FirstOrDefault(c => c.Header?.ToString() == targetHeader);

                if (sourceCol != null && targetCol != null
                    && ctx.ReorderService.CanReorderHeaders(sourceColName, targetHeader))
                {
                    int sourceIndex = sourceCol.DisplayIndex;
                    int targetIndex = targetCol.DisplayIndex;

                    var pos = e.GetPosition(grid);
                    bool insertAfter = pos.X > (grid.Bounds.Width / 2.0);

                    sourceCol.DisplayIndex = ctx.ReorderService.CalculateNewDisplayIndex(
                        sourceIndex,
                        targetIndex,
                        insertAfter,
                        ctx.DataGrid.Columns.Count);

                    ctx.RefreshSummaryRowWidths?.Invoke();
                }
                e.Handled = true;
            }
        });
    }
}
