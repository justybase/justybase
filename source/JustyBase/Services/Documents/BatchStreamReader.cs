using System.Data;
using System.Data.Common;
using JustyBase.Core.Execution;

namespace JustyBase.Services.Documents;

/// <summary>
/// Synchronous <see cref="DbDataReader"/> over the shared runner's streamed
/// batches, so existing reader-based result loading (preview + spill in
/// <c>SqlResultsViewModel</c>) can consume runner output unchanged. Rows are
/// pulled lazily: the next batch is requested only when the current chunk is
/// exhausted, keeping memory bounded by one chunk plus the loaded result.
/// Pulls run synchronously on the caller's thread (the execution service runs
/// its orchestration inside <c>Task.Run</c>, i.e. without a synchronization
/// context, and the backend completes asynchronously) — the same blocking
/// shape the live reader had.
/// <para>
/// Ownership: the reader does NOT dispose <paramref name="enumerator"/>; the
/// caller owns the enumerator lifecycle (dispose it in a finally, which also
/// cancels the backend stream). A backend failure pulled mid-stream is thrown
/// from the pulling call (<see cref="Read"/>, <see cref="NextResult"/> or a
/// schema getter), mirroring a failing live reader; the terminal runner event
/// (Completed/Failed) is exposed via <see cref="EndEvent"/> when enumeration
/// ended cleanly through <see cref="NextResult"/>.
/// </para>
/// </summary>
public sealed class BatchStreamReader : DbDataReader
{
    private readonly IAsyncEnumerator<SqlExecutionEvent> _enumerator;
    private SqlExecutionEvent.Batch? _pendingBatch;
    private IReadOnlyList<IReadOnlyList<object?>> _rows = [];
    private int _rowPos = -1;
    private string[] _names = [];
    private string[] _types = [];
    private Type[] _fieldTypes = [];
    private short[]? _scales;
    private int _recordsAffected = -1;
    private bool _setLoaded;
    private bool _ended;
    private bool _disposed;

    /// <param name="enumerator">Runner enumerator positioned before the first event to consume.</param>
    /// <param name="firstBatch">First batch already pulled by the caller (logs/tracking happen there).</param>
    public BatchStreamReader(
        IAsyncEnumerator<SqlExecutionEvent> enumerator,
        SqlExecutionEvent.Batch firstBatch)
    {
        ArgumentNullException.ThrowIfNull(enumerator);
        ArgumentNullException.ThrowIfNull(firstBatch);
        _enumerator = enumerator;
        LoadSet(firstBatch);
    }

    /// <summary>Terminal runner event once enumeration ended (Completed), if reached without throwing.</summary>
    public SqlExecutionEvent? EndEvent { get; private set; }

    public override int Depth => 0;

    public override int FieldCount => _names.Length;

    public override bool HasRows => _setLoaded && _rows.Count > 0;

    public override bool IsClosed => _disposed;

    /// <summary>Records affected of the current zero-field set; -1 for query sets.</summary>
    public override int RecordsAffected => _recordsAffected;

    public override bool Read()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_setLoaded)
            return false;

        while (true)
        {
            if (_rowPos + 1 < _rows.Count)
            {
                _rowPos++;
                return true;
            }

            // Current chunk exhausted: pull the next event. Continuation chunks
            // of the same set extend the row list; anything else (next set,
            // end) means this set is drained — DbDataReader.Read must not cross
            // result-set boundaries on its own.
            var batch = PullNextBatch();
            if (batch is null)
                return false;
            if (batch.ColumnNames is null && batch.RecordsAffected < 0)
            {
                _rows = batch.Rows;
                _rowPos = -1;
                continue;
            }

            _pendingBatch = batch;
            return false;
        }
    }

    public override bool NextResult()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        while (true)
        {
            var batch = _pendingBatch ?? PullNextBatch();
            _pendingBatch = null;
            if (batch is null)
                return false;

            if (batch.ColumnNames is null && batch.RecordsAffected < 0)
            {
                // Continuation chunk of the set being left: discard and keep pulling.
                continue;
            }

            LoadSet(batch);
            return true;
        }
    }

    public override object GetValue(int ordinal)
    {
        ValidateOrdinal(ordinal);
        return CurrentRow[ordinal] ?? DBNull.Value;
    }

    public override int GetValues(object[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var row = CurrentRow;
        int count = Math.Min(values.Length, row.Count);
        for (int i = 0; i < count; i++)
            values[i] = row[i] ?? DBNull.Value;
        return count;
    }

    public override bool IsDBNull(int ordinal)
    {
        ValidateOrdinal(ordinal);
        return CurrentRow[ordinal] is null;
    }

    public override string GetName(int ordinal)
    {
        ValidateOrdinal(ordinal);
        return _names[ordinal];
    }

    public override string GetDataTypeName(int ordinal)
    {
        ValidateOrdinal(ordinal);
        return _types[ordinal];
    }

    public override Type GetFieldType(int ordinal)
    {
        ValidateOrdinal(ordinal);
        return _fieldTypes[ordinal];
    }

    public override object this[int ordinal] => GetValue(ordinal);

    public override object this[string name] => GetValue(GetOrdinal(name));

    public override bool GetBoolean(int ordinal) => GetTyped<bool>(ordinal);

    public override byte GetByte(int ordinal) => GetTyped<byte>(ordinal);

    public override char GetChar(int ordinal) => GetTyped<char>(ordinal);

    public override DateTime GetDateTime(int ordinal) => GetTyped<DateTime>(ordinal);

    public override decimal GetDecimal(int ordinal) => GetTyped<decimal>(ordinal);

    public override double GetDouble(int ordinal) => GetTyped<double>(ordinal);

    public override float GetFloat(int ordinal) => GetTyped<float>(ordinal);

    public override Guid GetGuid(int ordinal) => GetTyped<Guid>(ordinal);

    public override short GetInt16(int ordinal) => GetTyped<short>(ordinal);

    public override int GetInt32(int ordinal) => GetTyped<int>(ordinal);

    public override long GetInt64(int ordinal) => GetTyped<long>(ordinal);

    public override string GetString(int ordinal) => GetTyped<string>(ordinal);

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferIndex, int length)
    {
        var bytes = GetTyped<byte[]>(ordinal);
        if (buffer is null)
            return bytes.Length - dataOffset;
        int count = Math.Min(length, bytes.Length - (int)dataOffset);
        Array.Copy(bytes, dataOffset, buffer, bufferIndex, count);
        return count;
    }

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferIndex, int length)
    {
        var chars = GetTyped<string>(ordinal).ToCharArray();
        if (buffer is null)
            return chars.Length - dataOffset;
        int count = Math.Min(length, chars.Length - (int)dataOffset);
        Array.Copy(chars, dataOffset, buffer, bufferIndex, count);
        return count;
    }

    private T GetTyped<T>(int ordinal)
    {
        object value = GetValue(ordinal);
        if (value is T typed)
            return typed;
        if (value is DBNull)
            throw new InvalidCastException($"Column {ordinal} is null.");
        return (T)Convert.ChangeType(value, typeof(T), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    public override int GetOrdinal(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _names.Length; i++)
        {
            if (string.Equals(_names[i], name, StringComparison.Ordinal))
                return i;
        }
        for (int i = 0; i < _names.Length; i++)
        {
            if (string.Equals(_names[i], name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        throw new IndexOutOfRangeException($"Column '{name}' was not found.");
    }

    public override System.Collections.IEnumerator GetEnumerator()
    {
        while (Read())
            yield return this;
    }

    public override DataTable? GetSchemaTable()
    {
        if (_scales is null)
            return null;

        var table = new DataTable();
        table.Columns.Add("ColumnName", typeof(string));
        table.Columns.Add("DataTypeName", typeof(string));
        table.Columns.Add("NumericScale", typeof(short));
        for (int i = 0; i < _names.Length; i++)
        {
            var row = table.NewRow();
            row["ColumnName"] = _names[i];
            row["DataTypeName"] = _types[i];
            row["NumericScale"] = i < _scales.Length ? _scales[i] : (short)0;
            table.Rows.Add(row);
        }
        return table;
    }

    public override void Close() => _disposed = true;

    protected override void Dispose(bool disposing)
    {
        // Ownership of the enumerator stays with the caller (see class docs):
        // disposing it here would race the caller's terminal-event handling.
        // Deliberately no base.Dispose(disposing) call: DbDataReader's
        // implementation routes back into the virtual Close(), which would
        // recurse through these two members.
        _disposed = true;
    }

    private IReadOnlyList<object?> CurrentRow =>
        _rowPos >= 0 && _rowPos < _rows.Count
            ? _rows[_rowPos]
            : throw new InvalidOperationException("No current row. Call Read() and check its result first.");

    private void ValidateOrdinal(int ordinal)
    {
        if ((uint)ordinal >= (uint)_names.Length)
            throw new IndexOutOfRangeException($"Column ordinal {ordinal} is out of range (FieldCount={_names.Length}).");
    }

    private void LoadSet(SqlExecutionEvent.Batch batch)
    {
        _names = batch.ColumnNames is { } names ? [.. names] : [];
        _types = batch.ColumnTypes is { } types ? [.. types] : [];
        _fieldTypes = batch.FieldTypes is { } fieldTypes
            ? [.. fieldTypes]
            : InferFieldTypes(batch);
        _scales = batch.NumericScales is { } scales ? [.. scales] : null;
        _recordsAffected = batch.ColumnNames is null ? batch.RecordsAffected : -1;
        _rows = batch.Rows;
        _rowPos = -1;
        _setLoaded = true;
    }

    private static Type[] InferFieldTypes(SqlExecutionEvent.Batch batch)
    {
        int count = batch.ColumnNames?.Count ?? 0;
        var result = new Type[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = typeof(object);
            foreach (var row in batch.Rows)
            {
                if (i < row.Count && row[i] is not null)
                {
                    result[i] = row[i]!.GetType();
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Pulls the next batch from the runner enumerator (sync-over-async).
    /// Started events are skipped; Completed ends the stream (see
    /// <see cref="EndEvent"/>); Failed rethrows its error.
    /// </summary>
    private SqlExecutionEvent.Batch? PullNextBatch()
    {
        if (_ended)
            return null;

        while (true)
        {
            bool moved = _enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult();
            if (!moved)
            {
                _ended = true;
                return null;
            }

            switch (_enumerator.Current)
            {
                case SqlExecutionEvent.Started:
                    continue;
                case SqlExecutionEvent.Batch batch:
                    return batch;
                case SqlExecutionEvent.Completed completed:
                    _ended = true;
                    EndEvent = completed;
                    return null;
                case SqlExecutionEvent.Failed failed:
                    _ended = true;
                    EndEvent = failed;
                    throw failed.Error;
                default:
                    continue;
            }
        }
    }
}
