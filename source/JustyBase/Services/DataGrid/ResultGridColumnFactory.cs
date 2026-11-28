using Avalonia.Controls.DataGridFiltering;
using Avalonia.Controls.DataGridSearching;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions.CompiledBindings;
using JustyBase.Converters;
using JustyBase.Helpers;
using JustyBase.Models;
using JustyBase.Views.Tools;

namespace JustyBase.Services.DataGrid;

/// <summary>
/// Creates result-grid columns with consistent binding and formatting rules.
/// </summary>
public static class ResultGridColumnFactory
{
    public static DataGridBoundColumn CreateColumn(
        TableOfSqlResults table,
        int index,
        FuncDataTemplate<object> headerTemplate,
        IDictionary<string, int> pinnedColumns,
        IList<IValueConverter> valueConverters)
    {
        var nullConverter = CreateNullValueConverter(table, index);
        valueConverters.Add(nullConverter);

        // In the virtual flat grouping mode the grid's items are either real TableRows or
        // synthetic group headers. Falling back to the header's display text keeps the same
        // columns usable for both kinds without a second column set.
        // The path name must match SortMemberPath/SearchMemberPath ("Fields[i]") so the grid's
        // compiled-binding accessor can serve sorting, filtering and search when reflection is
        // disabled in trimmed/Native AOT builds. The getter still handles group header rows.
        var cellValueBinding = CompiledBindingFactory.OneWay<object, object?>(
            $"{TableOfSqlResults.FIELDS_WORD}[{index}]",
            item => GetCellValue(item, index),
            nullConverter);

        DataGridBoundColumn col = table.TypeCodes[index] == TypeCode.Boolean
            ? CreateCheckBoxColumn(table, index, headerTemplate, cellValueBinding)
            : CreateTextColumn(table, index, headerTemplate, cellValueBinding);

        // Enable the grid search adapter (Ctrl+F) to read this column's values
        // through the same Fields[index] path used by the cell binding.
        DataGridColumnSearch.SetSearchMemberPath(col, $"{TableOfSqlResults.FIELDS_WORD}[{index}]");

        ConfigureBuiltInColumnFilter(table, index, col);

        if (col.Header is string header && pinnedColumns.TryGetValue(header, out var displayIndex))
        {
            col.DisplayIndex = displayIndex;
        }

        return col;
    }

    /// <summary>
    /// Value shown in one cell. Virtual group headers carry no group-header slot in the grid, so
    /// their label is rendered in the leftmost data column (TanStack's sticky group cell) and the
    /// remaining cells stay empty rather than showing a row of NULLs.
    /// </summary>
    public static object? GetCellValue(object? item, int index) => item switch
    {
        TableRow row => index >= 0 && index < row.Fields.Length ? row.Fields[index] : null,
        // A group row has no group-header slot in the flat grid. The grouping column shows the
        // label with its expander glyph (<c>NAME = VALUE (count)</c>), aggregated columns show
        // their own aggregate, and everything else stays empty. The expander sits next to the
        // value instead of in a separate left gutter.
        VirtualGroupHeaderRow header when header.ColumnIndex == index =>
            $"{(header.IsExpanded ? "▾" : "▸")} {header.Label}",
        VirtualGroupHeaderRow header when header.Aggregates?.TryGetValue(index, out string? aggregate) == true =>
            aggregate,
        VirtualGroupHeaderRow => string.Empty,
        _ => null
    };

    private static void ConfigureBuiltInColumnFilter(TableOfSqlResults table, int index, DataGridBoundColumn col)
    {
        string fieldsPath = $"{TableOfSqlResults.FIELDS_WORD}[{index}]";

        col.SortMemberPath = fieldsPath;
        col.ColumnKey = $"col{index}";
        var valueAccessor = new DataGridColumnValueAccessor<TableRow, object?>(row => row == null || index < 0 || index >= row.Fields.Length ? null : row.Fields[index]);
        DataGridColumnFilter.SetValueAccessor(col, valueAccessor);
        col.ShowFilterButton = true;
        col.FilterFlyout = new CascadingDistinctValueFilterFlyout
        {
            Column = col,
            ValueAccessor = valueAccessor,
            ColumnTypeCode = table.TypeCodes[index],
            Placement = PlacementMode.Bottom
        };
    }

    private static CustomDataGridCheckBoxColumn CreateCheckBoxColumn(
        TableOfSqlResults table,
        int index,
        FuncDataTemplate<object> headerTemplate,
        CompiledBinding cellValueBinding)
    {
        return new CustomDataGridCheckBoxColumn()
        {
            Header = table.Headers[index],
            HeaderTemplate = headerTemplate,
            MaxWidth = 1_000,
            Binding = cellValueBinding,
            Width = DataGridLength.SizeToHeader,
            IsReadOnly = true,
            CanUserSort = true,
            CustomSortComparer = new CustomResultComparer(table.TypeCodes[index], index),
            IsThreeState = true,
        };
    }

    private static DataGridBoundColumn CreateTextColumn(
        TableOfSqlResults table,
        int index,
        FuncDataTemplate<object> headerTemplate,
        CompiledBinding cellValueBinding)
    {
        DataGridBoundColumn col = new CustomDataGridTextColumn()
        {
            Header = table.Headers[index],
            HeaderTemplate = headerTemplate,
            MaxWidth = 1_000,
            Binding = cellValueBinding,
            Width = DataGridLength.SizeToHeader,
            IsReadOnly = true,
            CanUserSort = true,
            CustomSortComparer = new CustomResultComparer(table.TypeCodes[index], index),
            SelectedFieldIndex = index
        };

        if (ShouldApplyPinnedStyle(table.TypeCodes[index]))
        {
            col.CellStyleClasses.Add("pinnedStyle");
        }

        // Value colours follow the result type, like the VS Code / web clients. The
        // brushes are theme-aware and defined in App.axaml.
        string valueClass = table.TypeCodes[index] switch
        {
            TypeCode.Boolean => "boolValue",
            TypeCode.DateTime => "temporalValue",
            TypeCode.Char or TypeCode.String => "textValue",
            _ => "numericValue"
        };

        col.CellStyleClasses.Add(valueClass);

        return col;
    }

    private static NullValueConverter CreateNullValueConverter(TableOfSqlResults table, int index)
    {
        var converter = new NullValueConverter();

        if (table.TypeCodes[index] == TypeCode.Decimal)
        {
            var scale = table.GetNumericScale(index);
            converter.NumericFormat = $"N{(scale <= 0 ? 1 : scale)}";
        }
        else if ((table.TypeCodes[index] == TypeCode.Int32 || table.TypeCodes[index] == TypeCode.Int64) &&
                 ShouldApplyDateIntFormat(table, index))
        {
            converter.NumericIntFormat = "#### ## ##";
        }

        return converter;
    }

    private static bool ShouldApplyDateIntFormat(TableOfSqlResults table, int index)
    {
        foreach (TableRow item in table.Rows.Take(50))
        {
            if (!DateOnly.TryParseExact(item.Fields[index]?.ToString(), "yyyyMMdd", out _))
            {
                return false;
            }
        }
        return true;
    }

    private static bool ShouldApplyPinnedStyle(TypeCode typeCode)
    {
        return typeCode == TypeCode.Char || typeCode == TypeCode.SByte || typeCode == TypeCode.Int16
            || typeCode == TypeCode.Int32 || typeCode == TypeCode.Int64 || typeCode == TypeCode.Single
            || typeCode == TypeCode.Double || typeCode == TypeCode.Decimal;
    }
}

