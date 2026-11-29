using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace JustyBase.Controls.ResultGrid;

/// <summary>
/// Read-only, lazily materialized row list for the result grid. A grouped result can expose
/// hundreds of thousands of flattened rows; building one <see cref="ResultGridRow"/> per index
/// on every expand/collapse click is the expensive part of regrouping, so the list computes a
/// row only when the grid asks for a visible index and caches it until the layout moves.
/// The list is observable: replacing the provider (or a collapse/expand) raises one Reset, which
/// makes TreeDataGrid re-read the rows in the viewport instead of rebuilding the whole model.
/// </summary>
internal sealed class VirtualResultRows :
    IList<ResultGridRow>,
    IList,
    IReadOnlyList<ResultGridRow>,
    INotifyCollectionChanged,
    INotifyPropertyChanged
{
    private readonly Dictionary<int, ResultGridRow> _cache = [];
    private Func<int, ResultGridRow>? _provider;
    private int _count;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Rows materialized since the last layout change. Tests use it to prove that
    /// expand/collapse does not walk the whole result.</summary>
    internal int MaterializedCount => _cache.Count;

    public int Count => _count;

    public bool IsReadOnly => true;

    public ResultGridRow this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            if (_cache.TryGetValue(index, out ResultGridRow? cached))
            {
                return cached;
            }

            ResultGridRow row = _provider?.Invoke(index) ?? ResultGridRow.Placeholder;
            _cache[index] = row;
            return row;
        }

        set => throw new NotSupportedException();
    }

    /// <summary>Installs a new row provider and resets every realized row.</summary>
    public void SetProvider(Func<int, ResultGridRow>? provider, int count)
    {
        _provider = provider;
        _count = Math.Max(0, count);
        Reload();
    }

    /// <summary>Keeps the provider but re-reads the rows, for example after a group toggled.</summary>
    public void Reload()
    {
        _cache.Clear();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public IEnumerator<ResultGridRow> GetEnumerator()
    {
        for (int i = 0; i < _count; i++)
        {
            yield return this[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Only materialized rows can be matched; TreeDataGrid addresses rows by index, so
    /// the virtual rows never need an item lookup that walks the whole result.</summary>
    public int IndexOf(ResultGridRow item)
    {
        if (item is null)
        {
            return -1;
        }

        foreach ((int index, ResultGridRow row) in _cache)
        {
            if (ReferenceEquals(row, item))
            {
                return index;
            }
        }

        return -1;
    }

    public bool Contains(ResultGridRow item) => IndexOf(item) >= 0;

    public void CopyTo(ResultGridRow[] array, int arrayIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (arrayIndex < 0 || arrayIndex + _count > array.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(arrayIndex));
        }

        for (int i = 0; i < _count; i++)
        {
            array[arrayIndex + i] = this[i];
        }
    }

    public void Add(ResultGridRow item) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public void Insert(int index, ResultGridRow item) => throw new NotSupportedException();

    public bool Remove(ResultGridRow item) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();

    // ---- non-generic IList: TreeDataGrid only accepts observable lists that are also IList ----

    bool IList.IsFixedSize => true;

    bool IList.IsReadOnly => true;

    bool ICollection.IsSynchronized => false;

    object ICollection.SyncRoot => this;

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException();
    }

    int IList.Add(object? value) => throw new NotSupportedException();

    bool IList.Contains(object? value) => value is ResultGridRow row && Contains(row);

    int IList.IndexOf(object? value) => value is ResultGridRow row ? IndexOf(row) : -1;

    void IList.Insert(int index, object? value) => throw new NotSupportedException();

    void IList.Remove(object? value) => throw new NotSupportedException();

    void ICollection.CopyTo(Array array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);
        for (int i = 0; i < _count; i++)
        {
            array.SetValue(this[i], index + i);
        }
    }
}
