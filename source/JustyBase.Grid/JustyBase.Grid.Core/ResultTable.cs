using System.Globalization;

namespace JustyBase.GridEngine;

/// <summary>How a cell is classified for styling, as the production result grid classes it.</summary>
public enum ResultCellKind
{
    Text,
    Numeric,
    Temporal,
    Boolean,
    Null,
}

/// <summary>
/// Presentation metadata for one result column. Formatting follows the production JustyBase
/// result grid: dates <c>yyyy-MM-dd HH:mm:ss</c>, decimal columns use the provider scale,
/// integer columns that look like <c>yyyyMMdd</c> are rendered as a date, booleans are text
/// with a glyph rather than a checkbox, and null is the token <c>NULL</c>.
/// </summary>
public sealed class ResultColumn
{
    public const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss";

    public ResultColumn(string header, TypeCode typeCode = TypeCode.String, string? typeName = null, int? numericScale = null)
    {
        Header = header;
        TypeCode = typeCode;
        TypeName = typeName ?? typeCode.ToString();
        NumericScale = numericScale;
    }

    public string Header { get; }

    public TypeCode TypeCode { get; }

    public string TypeName { get; }

    /// <summary>The provider scale of a decimal column, when the reader named one.</summary>
    public int? NumericScale { get; }

    /// <summary>An integer column whose sampled values all read as <c>yyyyMMdd</c> dates.</summary>
    public bool LooksLikeDateInt { get; internal set; }

    public string Badge => TypeCode switch
    {
        TypeCode.Boolean => "BOOL",
        TypeCode.DateTime => "DT",
        TypeCode.Decimal or TypeCode.Double or TypeCode.Single => "NUM",
        TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
            TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => "INT",
        _ => "TXT"
    };

    public bool IsNumeric => TypeCode is TypeCode.Decimal or TypeCode.Double or TypeCode.Single or
        TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
        TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64;

    public bool IsTemporal => TypeCode == TypeCode.DateTime;

    public bool IsBoolean => TypeCode == TypeCode.Boolean;

    public static bool IsNull(object? value) => value is null || value is DBNull;

    /// <summary>The styling kind of one cell: booleans by value, the rest by the column's type.</summary>
    public ResultCellKind KindOf(object? value)
    {
        if (IsNull(value))
        {
            return ResultCellKind.Null;
        }

        if (value is bool)
        {
            return ResultCellKind.Boolean;
        }

        if (IsNumeric)
        {
            return ResultCellKind.Numeric;
        }

        if (IsTemporal || value is DateTime or DateOnly or DateTimeOffset)
        {
            return ResultCellKind.Temporal;
        }

        return ResultCellKind.Text;
    }

    /// <summary>The cell's text as the grid shows and copies it. Decimals use the column scale
    /// (the legacy default of eight places without one), integers group by thousands, and a
    /// date-like integer column reads as <c>yyyy MM dd</c>.</summary>
    public string Format(object? value, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (IsNull(value))
        {
            return "NULL";
        }

        if (value is bool boolean)
        {
            return boolean ? "✓ true" : "✗ false";
        }

        if (value is DateTime dateTime)
        {
            return dateTime.ToString(DateTimeFormat, culture);
        }

        if (value is DateOnly dateOnly)
        {
            return dateOnly.ToString("yyyy-MM-dd", culture);
        }

        if (value is DateTimeOffset dateTimeOffset)
        {
            return dateTimeOffset.ToString(DateTimeFormat, culture);
        }

        if (value is float floatValue)
        {
            return floatValue.ToString(NumericFormat, culture);
        }

        if (value is double doubleValue)
        {
            return doubleValue.ToString(NumericFormat, culture);
        }

        if (value is decimal decimalValue)
        {
            return decimalValue.ToString(
                NumericScale is { } scale ? $"N{(scale <= 0 ? 1 : scale)}" : NumericFormat, culture);
        }

        if ((value is short or int or long) &&
            long.TryParse(
                Convert.ToString(value, CultureInfo.InvariantCulture),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out long whole))
        {
            return whole.ToString(NumericIntFormat, culture);
        }

        return Convert.ToString(value, culture) ?? string.Empty;
    }

    private const string NumericFormat = "N8";

    private string? NumericIntFormat => LooksLikeDateInt ? "#### ## ##" : "N0";

    /// <summary>Planned width from the header chrome and the column's type, as the production
    /// grid plans it: from the type's data width and the header's label, never from the widest
    /// value, so a long note cannot push the header actions away.</summary>
    public double PlannedWidth()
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
        const double actions = 3 * 20;
        const double padding = 16;
        double label = Math.Max(Header.Length, 4) * 7.2;
        return Math.Clamp(Math.Max(dataWidth, dragGrip + label + badge + actions + padding), 120, 640);
    }
}

/// <summary>One query result as the grid consumes it: the columns in result order and every
/// row's values beside them, a short row standing for missing trailing fields.</summary>
public sealed class ResultTableData
{
    public ResultTableData(IReadOnlyList<ResultColumn> columns, IReadOnlyList<object?[]> rows)
    {
        Columns = columns;
        Rows = rows;
    }

    public IReadOnlyList<ResultColumn> Columns { get; }

    public IReadOnlyList<object?[]> Rows { get; }

    public int ColumnCount => Columns.Count;

    public int RowCount => Rows.Count;

    /// <summary>A cell's value, null where the row is short or the field beyond the row.</summary>
    public object? ValueAt(int row, int column) =>
        column < Rows[row].Length ? Rows[row][column] : null;

    /// <summary>Builds a table from parallel header/type lists, sampling integer columns for
    /// the date-like rendering the production grid applies (the first 50 rows must all read
    /// as <c>yyyyMMdd</c>).</summary>
    public static ResultTableData Create(
        IReadOnlyList<string> headers,
        IReadOnlyList<TypeCode> typeCodes,
        IReadOnlyList<object?[]> rows,
        IReadOnlyList<string?>? typeNames = null,
        IReadOnlyList<int?>? numericScales = null)
    {
        var columns = new List<ResultColumn>(headers.Count);
        for (int index = 0; index < headers.Count; index++)
        {
            var column = new ResultColumn(
                headers[index],
                index < typeCodes.Count ? typeCodes[index] : TypeCode.String,
                typeNames is not null && index < typeNames.Count ? typeNames[index] : null,
                numericScales is not null && index < numericScales.Count ? numericScales[index] : null);
            if (column.TypeCode is TypeCode.Int32 or TypeCode.Int64)
            {
                column.LooksLikeDateInt = LooksLikeDate(rows, index);
            }

            columns.Add(column);
        }

        return new ResultTableData(columns, rows);
    }

    private static bool LooksLikeDate(IReadOnlyList<object?[]> rows, int index)
    {
        int inspected = 0;
        foreach (object?[] row in rows)
        {
            if (index >= row.Length)
            {
                return false;
            }

            if (!DateOnly.TryParseExact(
                    Convert.ToString(row[index], CultureInfo.InvariantCulture),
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
