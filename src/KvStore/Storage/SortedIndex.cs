namespace KvStore.Storage;

/// <summary>
/// A hand-written ordered index mapping string keys to values.
/// </summary>
/// <remarks>
/// Keys live in a sorted array, so lookups are a binary search (O(log n)) and
/// inserts/removes shift elements (O(n)). Keeping keys sorted makes
/// lexicographic RANGE queries a simple contiguous scan. Ordinal comparison
/// is used so ordering is byte-wise and culture-independent.
/// No built-in dictionary or map type is used.
/// </remarks>
/// <typeparam name="TValue">The value type stored against each key.</typeparam>
internal sealed class SortedIndex<TValue>
{
    private const int InitialCapacity = 16;

    private string[] _keys = new string[InitialCapacity];
    private TValue[] _values = new TValue[InitialCapacity];

    /// <summary>Gets the number of keys stored.</summary>
    public int Count { get; private set; }

    /// <summary>Looks up <paramref name="key"/>.</summary>
    public bool TryGet(string key, out TValue value)
    {
        int i = Find(key);
        if (i >= 0)
        {
            value = _values[i];
            return true;
        }

        value = default!;
        return false;
    }

    /// <summary>Inserts or replaces the value for <paramref name="key"/> (last write wins).</summary>
    /// <returns><c>true</c> if the key was new, <c>false</c> if an existing value was replaced.</returns>
    public bool Set(string key, TValue value)
    {
        int i = Find(key);
        if (i >= 0)
        {
            _values[i] = value;
            return false;
        }

        InsertAt(~i, key, value);
        return true;
    }

    /// <summary>Removes <paramref name="key"/> if present.</summary>
    public bool Remove(string key)
    {
        int i = Find(key);
        if (i < 0)
        {
            return false;
        }

        int tail = Count - i - 1;
        Array.Copy(_keys, i + 1, _keys, i, tail);
        Array.Copy(_values, i + 1, _values, i, tail);
        Count--;
        _keys[Count] = null!;
        _values[Count] = default!;
        return true;
    }

    /// <summary>Removes every key.</summary>
    public void Clear()
    {
        _keys = new string[InitialCapacity];
        _values = new TValue[InitialCapacity];
        Count = 0;
    }

    /// <summary>
    /// Returns the key/value pairs whose keys fall in [<paramref name="start"/>, <paramref name="end"/>]
    /// in ascending order. A <c>null</c> bound is unbounded on that side.
    /// </summary>
    public List<KeyValuePair<string, TValue>> Range(string? start, string? end)
    {
        var result = new List<KeyValuePair<string, TValue>>();
        int i = 0;
        if (start is not null)
        {
            i = Find(start);
            if (i < 0)
            {
                i = ~i;
            }
        }

        for (; i < Count; i++)
        {
            if (end is not null && string.CompareOrdinal(_keys[i], end) > 0)
            {
                break;
            }

            result.Add(new KeyValuePair<string, TValue>(_keys[i], _values[i]));
        }

        return result;
    }

    /// <summary>Returns every key/value pair in key order.</summary>
    public List<KeyValuePair<string, TValue>> All() => Range(null, null);

    /// <summary>Creates a copy of this index, cloning each value with <paramref name="cloneValue"/>.</summary>
    public SortedIndex<TValue> Clone(Func<TValue, TValue> cloneValue)
    {
        var copy = new SortedIndex<TValue>
        {
            _keys = (string[])_keys.Clone(),
            _values = new TValue[_values.Length],
            Count = Count,
        };
        for (int i = 0; i < Count; i++)
        {
            copy._values[i] = cloneValue(_values[i]);
        }

        return copy;
    }

    /// <summary>
    /// Binary search for <paramref name="key"/>. Returns its index if found,
    /// otherwise the bitwise complement of the index where it would be inserted.
    /// </summary>
    private int Find(string key)
    {
        int lo = 0;
        int hi = Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int cmp = string.CompareOrdinal(_keys[mid], key);
            if (cmp == 0)
            {
                return mid;
            }

            if (cmp < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return ~lo;
    }

    private void InsertAt(int index, string key, TValue value)
    {
        if (Count == _keys.Length)
        {
            Array.Resize(ref _keys, _keys.Length * 2);
            Array.Resize(ref _values, _values.Length * 2);
        }

        int tail = Count - index;
        Array.Copy(_keys, index, _keys, index + 1, tail);
        Array.Copy(_values, index, _values, index + 1, tail);
        _keys[index] = key;
        _values[index] = value;
        Count++;
    }
}
