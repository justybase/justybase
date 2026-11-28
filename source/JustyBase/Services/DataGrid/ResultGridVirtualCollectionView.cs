using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia.Collections;
using JustyBase.Models;

namespace JustyBase.Services.DataGrid;

/// <summary>
/// A read-only collection view over <see cref="ResultGridVirtualGrouping"/>. It reports the full
/// virtual row count to the grid (so the scrollbar and ScrollIntoView cover every expanded row)
/// but materializes a row only when the grid asks for it. Grouping is handled by the index rather
/// than by collection-view group objects, so the view is flat and never builds a group tree.
/// </summary>
public sealed class ResultGridVirtualCollectionView : IList, IDataGridCollectionView
{
    private ResultGridVirtualGrouping _grouping;
    private readonly DataGridSortDescriptionCollection _sortDescriptions = [];
    private object _currentItem = null!;
    private int _currentPosition = -1;

    public ResultGridVirtualCollectionView(ResultGridVirtualGrouping grouping)
    {
        _grouping = grouping ?? throw new ArgumentNullException(nameof(grouping));
        _currentItem = DataGridCollectionView.NewItemPlaceholder;
    }

    public ResultGridVirtualGrouping Grouping => _grouping;

    /// <summary>
    /// Swaps the index behind the same view instance and raises a single Reset. Keeping the view
    /// identity means the grid never detaches, so a rebuild (sort, regroup) cannot scroll the
    /// result back to the top or flash an empty grid.
    /// </summary>
    public void ReplaceGrouping(ResultGridVirtualGrouping grouping)
    {
        _grouping = grouping ?? throw new ArgumentNullException(nameof(grouping));
        _currentPosition = -1;
        _currentItem = DataGridCollectionView.NewItemPlaceholder;
        Refresh();
    }

    /// <summary>Raises a Reset so the grid re-reads Count after expansion or a filter change.</summary>
    public void Refresh()
        => CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));

    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public event EventHandler<DataGridCurrentChangingEventArgs>? CurrentChanging;
    public event EventHandler? CurrentChanged;

    // ---- IList / ICollection -------------------------------------------------

    public int Count => _grouping.TotalRows;
    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public object? this[int index]
    {
        get => _grouping.GetAt(index);
        set => throw new NotSupportedException();
    }

    public bool Contains(object? item) => _grouping.Contains(item);
    public int IndexOf(object? item) => _grouping.IndexOf(item);
    public void CopyTo(Array array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);
        for (int i = 0; i < Count; i++)
        {
            array.SetValue(_grouping.GetAt(i), index + i);
        }
    }

    public IEnumerator GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
        {
            yield return _grouping.GetAt(i)!;
        }
    }

    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();

    // ---- IDataGridCollectionView ---------------------------------------------

    public CultureInfo Culture { get; set; } = CultureInfo.CurrentCulture;
    public IEnumerable SourceCollection => _grouping.OrderedRows;
    public Func<object, bool>? Filter { get; set; }
    public bool CanFilter => false;
    public DataGridSortDescriptionCollection SortDescriptions => _sortDescriptions;
    public bool CanSort => false;
    public bool CanGroup => false;
    public bool IsGrouping => false;
    public int GroupingDepth => 0;
    public string GetGroupingPropertyNameAtDepth(int level) => string.Empty;
    public IAvaloniaReadOnlyList<object> Groups => null!;
    public bool IsEmpty => Count == 0;

    public IDisposable DeferRefresh() => new NoopDefer();

    public object CurrentItem
    {
        get => _currentItem;
        set => SetCurrent(value, IndexOf(value));
    }

    public int CurrentPosition => _currentPosition;
    public bool IsCurrentAfterLast => _currentPosition >= Count;
    public bool IsCurrentBeforeFirst => _currentPosition < 0;

    public bool MoveCurrentToFirst() => SetCurrentByPosition(0);
    public bool MoveCurrentToLast() => SetCurrentByPosition(Count - 1);
    public bool MoveCurrentToNext() => SetCurrentByPosition(_currentPosition + 1);
    public bool MoveCurrentToPrevious() => SetCurrentByPosition(_currentPosition - 1);

    public bool MoveCurrentTo(object item) => SetCurrent(item, IndexOf(item));

    public bool MoveCurrentToPosition(int position) => SetCurrentByPosition(position);

    private bool SetCurrentByPosition(int position)
    {
        if ((uint)position >= (uint)Count)
        {
            return false;
        }

        return SetCurrent(_grouping.GetAt(position)!, position);
    }

    private bool SetCurrent(object item, int position)
    {
        if (position < 0)
        {
            return false;
        }

        var changing = new DataGridCurrentChangingEventArgs();
        CurrentChanging?.Invoke(this, changing);
        if (changing.Cancel)
        {
            return false;
        }

        _currentItem = item;
        _currentPosition = position;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private sealed class NoopDefer : IDisposable
    {
        public void Dispose() { }
    }
}
