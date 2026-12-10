using System.Globalization;

namespace JustyBase.Services.Charts;

/// <summary>Chart shape for a result snapshot.</summary>
public enum ResultChartKind
{
    Line,
    Bar,
    Pie,
    Scatter
}

/// <summary>How one result column is used by a chart.</summary>
public enum ResultChartColumnKind
{
    Category,
    Numeric,
    DateTime
}

public sealed record ResultChartSeries(string Name, IReadOnlyList<double?> Values);

/// <summary>
/// Axis-ready chart model: category labels plus one value series per numeric
/// column (pie charts keep only the first numeric column).
/// </summary>
public sealed record ResultChartModel(
    ResultChartKind Kind,
    string? CategoryColumnName,
    IReadOnlyList<string> Categories,
    IReadOnlyList<ResultChartSeries> Series,
    string? Warning);

/// <summary>
/// Builds a chart model from a result snapshot. Column roles are detected
/// from the result type codes — a date/time column becomes the category axis,
/// otherwise the first text column does, and every numeric column becomes a
/// series. Text columns whose values mostly parse as numbers are treated as
/// numeric series (common for Excel/CSV-backed results). Oversized results
/// are stride-sampled so rendering stays bounded.
/// </summary>
public static class ResultChartBuilder
{
    public const int DefaultMaxPoints = 1000;

    public static ResultChartModel Build(
        IReadOnlyList<string> headers,
        IReadOnlyList<TypeCode> typeCodes,
        IReadOnlyList<IReadOnlyList<object?>> rows,
        ResultChartKind kind = ResultChartKind.Line,
        int maxPoints = DefaultMaxPoints)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        if (headers.Count == 0)
        {
            throw new InvalidOperationException("The result has no columns to chart.");
        }

        if (rows.Count == 0)
        {
            throw new InvalidOperationException("The result has no rows to chart.");
        }

        int columnCount = headers.Count;
        TypeCode TypeAt(int index) => index < typeCodes.Count ? typeCodes[index] : TypeCode.String;

        int categoryIndex = -1;
        for (int i = 0; i < columnCount && categoryIndex < 0; i++)
        {
            if (TypeAt(i) == TypeCode.DateTime)
            {
                categoryIndex = i;
            }
        }

        if (categoryIndex < 0)
        {
            for (int i = 0; i < columnCount && categoryIndex < 0; i++)
            {
                if (!IsNumericCode(TypeAt(i)))
                {
                    categoryIndex = i;
                }
            }
        }

        var numericIndexes = new List<int>();
        for (int i = 0; i < columnCount; i++)
        {
            if (i == categoryIndex)
            {
                continue;
            }

            if (IsNumericCode(TypeAt(i)) || LooksNumeric(rows, i))
            {
                numericIndexes.Add(i);
            }
        }

        if (numericIndexes.Count == 0)
        {
            throw new InvalidOperationException(
                "No numeric column to chart. Run a query that returns at least one numeric column.");
        }

        if (kind == ResultChartKind.Pie)
        {
            numericIndexes = [numericIndexes[0]];
        }

        int stride = Math.Max(1, (int)Math.Ceiling(rows.Count / (double)Math.Max(1, maxPoints)));
        var categories = new List<string>();
        var sampledRows = new List<IReadOnlyList<object?>>();
        for (int r = 0; r < rows.Count; r += stride)
        {
            sampledRows.Add(rows[r]);
            categories.Add(categoryIndex >= 0
                ? FormatCategory(ValueAt(rows[r], categoryIndex))
                : r.ToString(CultureInfo.InvariantCulture));
        }

        var series = numericIndexes
            .Select(index => new ResultChartSeries(
                headers[index],
                sampledRows.Select(row => ToDouble(ValueAt(row, index))).ToArray()))
            .ToArray();

        if (kind == ResultChartKind.Pie)
        {
            double total = series[0].Values.Sum(static v => Math.Abs(v ?? 0));
            if (total <= 0)
            {
                throw new InvalidOperationException("The pie series has no positive values to chart.");
            }
        }

        string? warning = stride > 1
            ? $"Sampled every {stride}th row ({sampledRows.Count:N0} of {rows.Count:N0} points)."
            : null;

        return new ResultChartModel(
            kind,
            categoryIndex >= 0 ? headers[categoryIndex] : null,
            categories,
            series,
            warning);
    }

    private static bool IsNumericCode(TypeCode code) => code is
        TypeCode.Byte or TypeCode.SByte or
        TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or
        TypeCode.UInt16 or TypeCode.UInt32 or TypeCode.UInt64 or
        TypeCode.Single or TypeCode.Double or TypeCode.Decimal;

    private static object? ValueAt(IReadOnlyList<object?> row, int index)
        => index < row.Count ? row[index] : null;

    private static bool LooksNumeric(IReadOnlyList<IReadOnlyList<object?>> rows, int columnIndex)
    {
        int sampled = 0;
        int parsed = 0;
        foreach (IReadOnlyList<object?> row in rows)
        {
            if (sampled >= 200)
            {
                break;
            }

            object? value = ValueAt(row, columnIndex);
            if (value is null or DBNull)
            {
                continue;
            }

            sampled++;
            if (ToDouble(value) is not null)
            {
                parsed++;
            }
        }

        return sampled >= 3 && parsed >= Math.Ceiling(sampled * 0.8);
    }

    private static double? ToDouble(object? value)
    {
        switch (value)
        {
            case null or DBNull:
                return null;
            case double d:
                return double.IsFinite(d) ? d : null;
            case float f:
                return float.IsFinite(f) ? f : null;
            case decimal m:
                return (double)m;
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            case string text:
                return double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsed)
                    && double.IsFinite(parsed)
                    ? parsed
                    : null;
            default:
                return null;
        }
    }

    private static string FormatCategory(object? value)
    {
        return value switch
        {
            null or DBNull => "(null)",
            DateTime dateTime => dateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly time => time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "(null)"
        };
    }
}
