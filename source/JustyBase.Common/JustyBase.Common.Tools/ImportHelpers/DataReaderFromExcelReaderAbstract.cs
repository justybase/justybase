using JustyBase.ImportExport.Import;
using JustyBase.PluginCommon.Contracts;
using SpreadSheetTasks;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace JustyBase.Common.Tools.ImportHelpers;

public sealed class DataReaderFromExcelReaderAbstract : IDataReader
{
    private readonly ExcelReaderAbstract _excelAbstractReader;
    private readonly IReadOnlyList<ImportColumnKind> _kinds;
    private readonly IReadOnlyList<string> _normalizedHeaders;
    private readonly bool _isCsvReader;
    private readonly CsvReader? _csvReader;//special case becouse of that excel cannot store decimals but Csv can..
    public DataReaderFromExcelReaderAbstract(
        ExcelReaderAbstract excelReader,
        IReadOnlyList<ImportColumnKind> kinds,
        IReadOnlyList<string> normalizedHeaders)
    {
        ArgumentNullException.ThrowIfNull(excelReader, nameof(excelReader));
        ArgumentNullException.ThrowIfNull(kinds, nameof(kinds));
        ArgumentNullException.ThrowIfNull(normalizedHeaders, nameof(normalizedHeaders));
        _excelAbstractReader = excelReader;
        _kinds = kinds;
        _normalizedHeaders = normalizedHeaders;
        _isCsvReader = _excelAbstractReader is CsvReader;
        if (_isCsvReader)
        {
            _csvReader = _excelAbstractReader as CsvReader;
        }
    }

    public object this[int i] => _excelAbstractReader.GetValue(i);

    public object this[string name] => throw new NotImplementedException();

    public int Depth => throw new NotImplementedException();

    private bool _isClosed;
    public bool IsClosed => _isClosed;

    public int RecordsAffected => throw new NotImplementedException();

    public int FieldCount => _excelAbstractReader.FieldCount;

    public void Close()
    {
        _isClosed = true;
    }

    public void Dispose()
    {
        Close();
    }

    public bool GetBoolean(int i)
    {
        ref var w = ref _excelAbstractReader.GetNativeValue(i);
        if (w.type == ExcelDataType.Boolean)
        {
            return w.boolValue;
        }
        else if (w.type == ExcelDataType.Int64)
        {
            return w.int64Value switch
            {
                0 => false,
                1 => true,
                _ => throw new FormatException($"'{GetString(i)}' is not a supported boolean value.")
            };
        }
        else if (w.type == ExcelDataType.Int32)
        {
            return w.int32Value switch
            {
                0 => false,
                1 => true,
                _ => throw new FormatException($"'{GetString(i)}' is not a supported boolean value.")
            };
        }
        else
        {
            if (bool.TryParse(GetString(i), out bool parsed))
                return parsed;
            throw new FormatException($"'{GetString(i)}' is not a supported boolean value.");
        }
    }

    public byte GetByte(int i)
    {
        return Convert.ToByte(_excelAbstractReader.GetValue(i));
    }

    public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferoffset, int length)
    {
        throw new NotImplementedException();
    }

    public char GetChar(int i)
    {
        return Convert.ToChar(_excelAbstractReader.GetValue(i));
    }

    public long GetChars(int i, long fieldoffset, char[]? buffer, int bufferoffset, int length)
    {
        throw new NotImplementedException();
    }

    public IDataReader GetData(int i)
    {
        throw new NotImplementedException();
    }

    public string GetDataTypeName(int i)
    {
        return ImportColumnKindExtensions.GetNativeType(_kinds[i]).ToString();
    }

    public DateTime GetDateTime(int i)
    {
        ref var value = ref _excelAbstractReader.GetNativeValue(i);
        DateTime parsed = value.type == ExcelDataType.DateTime
            ? _excelAbstractReader.GetDateTime(i)
            : ParseDateTime(GetString(i));

        // A Date-overridden column must feed date-only values to the pipe;
        // Netezza DATE columns reject a timestamp string.
        return _kinds[i] == ImportColumnKind.Date
            ? parsed.Date
            : parsed;
    }

    private static DateTime ParseDateTime(string raw)
    {
        if (DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime currentCulture))
            return currentCulture;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime invariant))
            return invariant;
        throw new FormatException($"'{raw}' is not a valid date or timestamp.");
    }

    public decimal GetDecimal(int i)
    {
        if (_isCsvReader)//special case becouse of that excel connot store decimals but Csv can..
        {
            if (_csvReader!.IsDecimal(i))
                return _csvReader.GetDecimal(i);

            return ParseDecimal(GetString(i));
        }
        else
        {
            ref var value = ref _excelAbstractReader.GetNativeValue(i);
            return value.type switch
            {
                ExcelDataType.Int64 => value.int64Value,
                ExcelDataType.Int32 => value.int32Value,
                ExcelDataType.Double => DoubleToDecimal(value.doubleValue),
                _ => ParseDecimal(GetString(i))
            };
        }
    }

    public double GetDouble(int i)
    {
        return _excelAbstractReader.GetDouble(i);
    }

    // Matches the trim annotation of IDataRecord.GetFieldType (IL2093):
    // implementations must declare the same DynamicallyAccessedMembers usage.
    [return: DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    public Type GetFieldType(int i)
    {
        return ImportColumnKindExtensions.GetNativeType(_kinds[i]);
    }

    public float GetFloat(int i)
    {
        return (float)_excelAbstractReader.GetDouble(i);
    }

    public Guid GetGuid(int i)
    {
        throw new NotImplementedException();
    }

    public short GetInt16(int i)
    {
        return (short)_excelAbstractReader.GetInt32(i);
    }

    public int GetInt32(int i)
    {
        return _excelAbstractReader.GetInt32(i);
    }

    public long GetInt64(int i)
    {
        ref var value = ref _excelAbstractReader.GetNativeValue(i);
        if (_isCsvReader && _csvReader!.IsDecimal(i))
            return ToInt64(_csvReader.GetDecimal(i), GetString(i));

        return value.type switch
        {
            ExcelDataType.Int64 => value.int64Value,
            ExcelDataType.Int32 => value.int32Value,
            ExcelDataType.Double => ToInt64(value.doubleValue, GetString(i)),
            _ => ParseInt64(GetString(i))
        };
    }

    public string GetName(int i)
    {
        return _normalizedHeaders[i];
    }

    public int GetOrdinal(string name)
    {
        // Manual scan — the previous per-call ToArray() allocated on every lookup.
        for (int i = 0; i < _normalizedHeaders.Count; i++)
        {
            if (string.Equals(_normalizedHeaders[i], name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    public DataTable? GetSchemaTable()
    {
        return null;
    }

    public string GetString(int i)
    {
        return _excelAbstractReader.GetString(i);
    }

    public object GetValue(int i)
    {
        if (IsDBNull(i))
            return DBNull.Value;

        return _kinds[i] switch
        {
            ImportColumnKind.Integer => GetInt64(i),
            ImportColumnKind.Numeric => GetDecimal(i),
            ImportColumnKind.Nvarchar => GetString(i),
            ImportColumnKind.Date => GetDateTime(i).Date,
            ImportColumnKind.TimeStamp => GetDateTime(i),
            ImportColumnKind.Boolean => GetBoolean(i),
            _ => GetString(i),
        };
    }

    public int GetValues(object[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = GetValue(i);
        }
        return values.Length;
    }

    public bool IsDBNull(int i)
    {
        ref var valTmp = ref _excelAbstractReader.GetNativeValue(i);
        return valTmp.type == ExcelDataType.Null;
    }

    // (decimal)double expands the exact binary value (0.1 -> 0.1000000000000000055511151231m),
    // which NUMERIC(p,s) targets reject for exceeding their scale. Go through the shortest
    // round-trip text so the decimal is the value the spreadsheet actually holds (0.1m).
    private static decimal DoubleToDecimal(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new OverflowException("Excel numeric cell is not finite.");
        }

        return decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static decimal ParseDecimal(string raw)
    {
        if (decimal.TryParse(raw, ImportEssentials.NumberExcelStyle, CultureInfo.CurrentCulture, out decimal currentCulture))
            return currentCulture;
        if (decimal.TryParse(raw, ImportEssentials.NumberExcelStyle, CultureInfo.InvariantCulture, out decimal invariant))
            return invariant;
        throw new FormatException($"'{raw}' is not a valid numeric value.");
    }

    private static long ParseInt64(string raw)
    {
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.CurrentCulture, out long currentCulture))
            return currentCulture;
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long invariant))
            return invariant;
        decimal decimalValue = ParseDecimal(raw);
        return ToInt64(decimalValue, raw);
    }

    private static long ToInt64(double value, string raw)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value != Math.Truncate(value)
            || value < long.MinValue || value > long.MaxValue)
            throw new FormatException($"'{raw}' is not an integer value.");
        return checked((long)value);
    }

    private static long ToInt64(decimal value, string raw)
    {
        if (decimal.Truncate(value) != value || value < long.MinValue || value > long.MaxValue)
            throw new FormatException($"'{raw}' is not an integer value.");
        return checked((long)value);
    }

    public bool NextResult()
    {
        throw new NotImplementedException();
    }

    public bool Read()
    {
        if (!_isClosed)
        {
            _isClosed = !_excelAbstractReader.Read();
        }
        return !_isClosed;
    }
}
