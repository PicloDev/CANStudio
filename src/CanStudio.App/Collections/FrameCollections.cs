using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace CanStudio.Collections;

public sealed class RingBuffer<T>
{
    private readonly T[] _items;
    private int _head;
    private int _count;

    public RingBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _items = new T[capacity];
    }

    public int Count => _count;
    public int Capacity => _items.Length;

    public void Add(T item)
    {
        if (_count < _items.Length)
        {
            var tail = (_head + _count) % _items.Length;
            _items[tail] = item;
            _count++;
            return;
        }
        _items[_head] = item;
        _head = (_head + 1) % _items.Length;
    }

    public void Clear()
    {
        Array.Clear(_items, 0, _items.Length);
        _head = 0;
        _count = 0;
    }

    public T[] ToArray()
    {
        if (_count == 0) return [];
        var result = new T[_count];
        var firstPart = Math.Min(_count, _items.Length - _head);
        Array.Copy(_items, _head, result, 0, firstPart);
        if (firstPart < _count)
            Array.Copy(_items, 0, result, firstPart, _count - firstPart);
        return result;
    }

    public void CopyMatching(Func<T, bool>? predicate, List<T> destination)
    {
        destination.Clear();
        for (var i = 0; i < _count; i++)
        {
            var item = _items[(_head + i) % _items.Length];
            if (predicate is null || predicate(item))
                destination.Add(item);
        }
    }
}

public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    private static readonly PropertyChangedEventArgs CountChangedArgs = new("Count");
    private static readonly PropertyChangedEventArgs IndexerChangedArgs = new("Item[]");
    private static readonly NotifyCollectionChangedEventArgs ResetChangedArgs = new(NotifyCollectionChangedAction.Reset);

    public int AppendAndTrim(IReadOnlyList<T> items, int maxCount)
    {
        if (items.Count == 0) return 0;
        CheckReentrancy();
        var removedCount = 0;
        if (Items is List<T> list)
        {
            if (items.Count >= maxCount)
            {
                removedCount = list.Count;
                list.Clear();
                var start = items.Count - maxCount;
                for (var i = start; i < items.Count; i++) list.Add(items[i]);
            }
            else
            {
                var overflow = list.Count + items.Count - maxCount;
                if (overflow > 0)
                {
                    removedCount = overflow;
                    list.RemoveRange(0, overflow);
                }
                for (var i = 0; i < items.Count; i++) list.Add(items[i]);
            }
        }
        else
        {
            if (items.Count >= maxCount)
            {
                removedCount = Items.Count;
                Items.Clear();
                for (var i = items.Count - maxCount; i < items.Count; i++) Items.Add(items[i]);
            }
            else
            {
                var overflow = Items.Count + items.Count - maxCount;
                if (overflow > 0)
                {
                    removedCount = overflow;
                    for (var i = 0; i < overflow; i++) Items.RemoveAt(0);
                }
                for (var i = 0; i < items.Count; i++) Items.Add(items[i]);
            }
        }
        RaiseReset();
        return removedCount;
    }

    public void ReplaceAll(IReadOnlyList<T> items)
    {
        CheckReentrancy();
        if (Items is List<T> list)
        {
            list.Clear();
            if (list.Capacity < items.Count) list.Capacity = items.Count;
            for (var i = 0; i < items.Count; i++) list.Add(items[i]);
        }
        else
        {
            Items.Clear();
            for (var i = 0; i < items.Count; i++) Items.Add(items[i]);
        }
        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(CountChangedArgs);
        OnPropertyChanged(IndexerChangedArgs);
        OnCollectionChanged(ResetChangedArgs);
    }
}
