using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using JustyBase.Converters;
using JustyBase.Models;

namespace JustyBase.Controls.ResultGrid;

/// <summary>
/// Presentation metadata for one result column. Formatting follows the legacy grid:
/// dates <c>yyyy-MM-dd HH:mm:ss</c>, decimal columns use the provider scale, integer
/// columns that look like <c>yyyyMMdd</c> are rendered as a date, and booleans are text.
/// </summary>
public sealed class ResultGridColumn
{
    private readonly NullValueConverter _converter;

    public ResultGridColumn(TableOfSqlResults table, int index)
    {
        Index = index;
        Header = index >= 0 && index < table.Headers.Count ? table.Headers[index] : string.Empty;
        TypeCode = index >= 0 && index < table.TypeCodes.Count ? table.TypeCodes[index] : TypeCode.String;
        TypeName = index >= 0 && index < table.DataTypeNames.Count ? table.DataTypeNames[index] : TypeCode.ToString();
        _converter = CreateConverter(table, index);
        Width = CalculateWidth();
    }

    public int Index { get; }

    public string Header { get; }

    public TypeCode TypeCode { get; }

    public string TypeName { get; }

    public double Width { get; }

    public string Badge => TypeCode switch
    {
        TypeCode.Boolean => "BOOL",
        TypeCode.DateTime => "DT",
        TypeCode.Decimal or TypeCode.Double or TypeCode.Single => "NUM",
        TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
            TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => "INT",
        _ => "TXT"
    };

    public string TypeClass => TypeCode switch
    {
        TypeCode.Boolean => "typeBool",
        TypeCode.DateTime => "typeTemporal",
        TypeCode.Decimal or TypeCode.Double or TypeCode.Single or TypeCode.Byte or TypeCode.SByte or
            TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or
            TypeCode.Int64 or TypeCode.UInt64 => "typeNumeric",
        _ => "typeText"
    };

    public bool IsNumeric => TypeCode is TypeCode.Decimal or TypeCode.Double or TypeCode.Single or
        TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
        TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64;

    public bool IsTemporal => TypeCode == TypeCode.DateTime;

    public bool IsBoolean => TypeCode == TypeCode.Boolean;

    public static bool IsNull(object? value) => value is null || value is DBNull;

    public string Format(object? value)
    {
        if (IsNull(value))
        {
            return "NULL";
        }

        if (value is bool boolean)
        {
            return boolean ? "true" : "false";
        }

        return _converter.Convert(value, typeof(string), null, CultureInfo.CurrentCulture)?.ToString()
            ?? string.Empty;
    }

    /// <summary>
    /// Builds the cell content. <c>NULL</c> is a bordered badge so it cannot be mistaken
    /// for a literal string, and booleans are text with a glyph rather than a checkbox.
    /// </summary>
    public Control BuildCell(object? value)
    {
        if (IsNull(value))
        {
            var badge = new Border
            {
                Classes = { "nullBadge" },
                Child = new TextBlock
                {
                    Text = "NULL",
                    Classes = { "nullBadgeText" },
                },
            };
            ToolTip.SetTip(badge, "SQL NULL - no value");
            return badge;
        }

        string text = Format(value);
        string className;
        bool right = false;

        if (value is bool boolean)
        {
            className = boolean ? "boolTrue" : "boolFalse";
            text = boolean ? "\u2713 true" : "\u2717 false";
        }
        else if (IsNumeric)
        {
            className = "numeric";
            right = true;
        }
        else if (IsTemporal)
        {
            className = "temporal";
        }
        else
        {
            className = "text";
        }

        var block = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
            HorizontalAlignment = right ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
        };
        block.Classes.Add("resultCell");
        block.Classes.Add(className);
        return block;
    }

    /// <summary>
    /// Width is planned from the header chrome (grip, alias, badge and actions), not from
    /// the widest value in the column: a long note must not push the filter away.
    /// </summary>
    private double CalculateWidth()
    {
        double dataWidth = TypeCode switch
        {
            TypeCode.Boolean => 130,
            TypeCode.DateTime => 190,
            TypeCode.Decimal or TypeCode.Double or TypeCode.Single => 150,
            TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
                TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => 130,
            _ => Header.Length > 18 ? 300 : 220
        };

        const double dragGrip = 14;
        const double badge = 34;
        const double actions = 3 * 22;
        const double padding = 16;
        double label = Math.Max(Header.Length, 4) * 7.2;
        return Math.Clamp(Math.Max(dataWidth, dragGrip + label + badge + actions + padding), 120, 640);
    }

    private static NullValueConverter CreateConverter(TableOfSqlResults table, int index)
    {
        var converter = new NullValueConverter();
        if (index < 0 || index >= table.TypeCodes.Count)
        {
            return converter;
        }

        if (table.TypeCodes[index] == TypeCode.Decimal)
        {
            int scale = table.GetNumericScale(index);
            converter.NumericFormat = $"N{(scale <= 0 ? 1 : scale)}";
        }
        else if ((table.TypeCodes[index] == TypeCode.Int32 || table.TypeCodes[index] == TypeCode.Int64) &&
                 LooksLikeDate(table, index))
        {
            converter.NumericIntFormat = "#### ## ##";
        }

        return converter;
    }

    private static bool LooksLikeDate(TableOfSqlResults table, int index)
    {
        int inspected = 0;
        foreach (TableRow item in table.Rows)
        {
            if (index >= item.Fields.Length)
            {
                return false;
            }

            if (!DateOnly.TryParseExact(
                    Convert.ToString(item.Fields[index], CultureInfo.InvariantCulture),
                    "yyyyMMdd",
                    out _))
            {
                return false;
            }

            if (++inspected >= 50)
            {
                return true;
            }
        }

        return inspected > 0;
    }
}
