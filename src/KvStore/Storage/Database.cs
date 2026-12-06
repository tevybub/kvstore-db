using System.Globalization;

namespace KvStore.Storage;

/// <summary>
/// The key-value database: an in-memory <see cref="SortedIndex{TValue}"/> rebuilt
/// from, and kept durable by, an <see cref="AppendLog"/>.
/// </summary>
/// <remarks>
/// <para>
/// Every mutation is expressed as one or more log records (for example
/// <c>SET key value</c>). A record is written to disk first and then applied to
/// memory through <see cref="Apply"/>; on startup the same <see cref="Apply"/>
/// replays the log, so the rebuilt state always matches what was acknowledged.
/// </para>
/// <para>
/// Expiry times are stored as absolute Unix milliseconds and enforced lazily:
/// an expired key is dropped the next time it is touched.
/// </para>
/// <para>
/// Transactions apply writes to memory right away (so reads inside the
/// transaction see them) but hold their log records back until COMMIT.
/// ABORT restores a snapshot taken at BEGIN.
/// </para>
/// </remarks>
internal sealed class Database : IDisposable
{
    // Log record operation names.
    private const string OpSet = "SET";
    private const string OpUpdate = "UPD"; // overwrite a string but keep its TTL (used by INCR/DECR)
    private const string OpDelete = "DEL";
    private const string OpExpireAt = "EXPIREAT";
    private const string OpHashSet = "HSET";
    private const string OpLeftPush = "LPUSH";
    private const string OpRightPush = "RPUSH";
    private const string OpLeftPop = "LPOP";
    private const string OpRightPop = "RPOP";
    private const string OpFlush = "FLUSH";

    private readonly AppendLog? _log;
    private readonly Func<long> _clock;

    private SortedIndex<Entry> _index = new();
    private SortedIndex<Entry>? _snapshot;
    private List<string[]>? _pendingRecords;

    private Database(AppendLog? log, Func<long> clock)
    {
        _log = log;
        _clock = clock;
    }

    /// <summary>Gets a value indicating whether a transaction is open.</summary>
    public bool InTransaction => _pendingRecords is not null;

    /// <summary>
    /// Opens the database backed by the log file at <paramref name="path"/>,
    /// replaying it to rebuild the in-memory index.
    /// </summary>
    /// <param name="path">The log file path (normally <c>data.db</c>).</param>
    /// <param name="clock">Returns the current Unix time in ms; overridable for tests.</param>
    public static Database Open(string path, Func<long>? clock = null)
    {
        var log = AppendLog.Open(path, out List<string[]> records);
        var db = new Database(log, clock ?? DefaultClock);
        foreach (string[] record in records)
        {
            db.Apply(record);
        }

        return db;
    }

    /// <summary>Creates a database with no backing file (used by tests).</summary>
    public static Database InMemory(Func<long>? clock = null) => new(null, clock ?? DefaultClock);

    // ---------------------------------------------------------------- strings

    /// <summary>GET: returns the string at <paramref name="key"/>, or <c>null</c>.</summary>
    public string? Get(string key) => LiveOfKind(key, EntryKind.String)?.Text;

    /// <summary>SET: stores <paramref name="value"/> at <paramref name="key"/>, clearing any TTL.</summary>
    public void Set(string key, string value) => Write([OpSet, key, value]);

    /// <summary>MSET: stores several pairs atomically.</summary>
    public void MultiSet(IReadOnlyList<KeyValuePair<string, string>> pairs)
    {
        var records = new List<string[]>(pairs.Count);
        foreach (KeyValuePair<string, string> pair in pairs)
        {
            records.Add([OpSet, pair.Key, pair.Value]);
        }

        Write([.. records]);
    }

    /// <summary>MGET: returns the string at each key (or <c>null</c>), in order.</summary>
    public string?[] MultiGet(IReadOnlyList<string> keys)
    {
        string?[] values = new string?[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            // MGET never errors on a wrong type; it just returns nil for it.
            Entry? entry = Live(keys[i]);
            values[i] = entry?.Kind == EntryKind.String ? entry.Text : null;
        }

        return values;
    }

    /// <summary>INCR/DECR: adds <paramref name="delta"/> to the integer at <paramref name="key"/>.</summary>
    /// <returns>The new value.</returns>
    public long IncrementBy(string key, long delta)
    {
        Entry? entry = LiveOfKind(key, EntryKind.String);
        long current = 0;
        if (entry is not null &&
            !long.TryParse(entry.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out current))
        {
            throw new CommandException("ERR value is not an integer or out of range");
        }

        long next;
        try
        {
            next = checked(current + delta);
        }
        catch (OverflowException)
        {
            throw new CommandException("ERR increment or decrement would overflow");
        }

        Write([OpUpdate, key, next.ToString(CultureInfo.InvariantCulture)]);
        return next;
    }

    // ------------------------------------------------------------ keyspace

    /// <summary>DEL: removes the given keys.</summary>
    /// <returns>How many keys existed and were removed.</returns>
    public int Delete(IReadOnlyList<string> keys)
    {
        var records = new List<string[]>();
        foreach (string key in keys)
        {
            if (Live(key) is not null && !records.Exists(r => r[1] == key))
            {
                records.Add([OpDelete, key]);
            }
        }

        Write([.. records]);
        return records.Count;
    }

    /// <summary>EXISTS: counts how many of the given keys exist.</summary>
    public int Exists(IReadOnlyList<string> keys)
    {
        int count = 0;
        foreach (string key in keys)
        {
            if (Live(key) is not null)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>EXPIRE: sets a time-to-live in seconds.</summary>
    /// <returns><c>true</c> if the key exists and the TTL was set.</returns>
    public bool Expire(string key, long seconds)
    {
        if (Live(key) is null)
        {
            return false;
        }

        if (seconds <= 0)
        {
            // A non-positive TTL expires the key immediately.
            Write([OpDelete, key]);
            return true;
        }

        long expiresAt = _clock() + checked(seconds * 1000);
        Write([OpExpireAt, key, expiresAt.ToString(CultureInfo.InvariantCulture)]);
        return true;
    }

    /// <summary>TTL: remaining seconds to live; -1 if no TTL, -2 if the key does not exist.</summary>
    public long TimeToLive(string key)
    {
        Entry? entry = Live(key);
        if (entry is null)
        {
            return -2;
        }

        if (entry.ExpiresAtMs is not long at)
        {
            return -1;
        }

        long remainingMs = at - _clock();
        return (remainingMs + 999) / 1000; // round up so a live key never reports 0
    }

    /// <summary>
    /// RANGE: keys in [<paramref name="start"/>, <paramref name="end"/>] in lexicographic
    /// order. A <c>null</c> bound is open-ended.
    /// </summary>
    public List<string> Range(string? start, string? end)
    {
        long now = _clock();
        var keys = new List<string>();
        foreach (KeyValuePair<string, Entry> pair in _index.Range(start, end))
        {
            if (!pair.Value.IsExpired(now))
            {
                keys.Add(pair.Key);
            }
        }

        return keys;
    }

    /// <summary>FLUSHDB: removes every key.</summary>
    public void FlushAll() => Write([OpFlush]);

    // --------------------------------------------------------------- hashes

    /// <summary>HSET: sets one or more fields in the hash at <paramref name="key"/>.</summary>
    /// <returns>How many fields were newly added.</returns>
    public int HashSet(string key, IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        Entry? entry = LiveOfKind(key, EntryKind.Hash);
        var records = new List<string[]>(fields.Count);
        int added = 0;
        foreach (KeyValuePair<string, string> field in fields)
        {
            bool isNew = (entry is null || !entry.Fields.TryGet(field.Key, out _))
                && !records.Exists(r => r[2] == field.Key);
            if (isNew)
            {
                added++;
            }

            records.Add([OpHashSet, key, field.Key, field.Value]);
        }

        Write([.. records]);
        return added;
    }

    /// <summary>HGET: returns one field of a hash, or <c>null</c>.</summary>
    public string? HashGet(string key, string field)
    {
        Entry? entry = LiveOfKind(key, EntryKind.Hash);
        return entry is not null && entry.Fields.TryGet(field, out string value) ? value : null;
    }

    /// <summary>HGETALL: every field/value pair of a hash, ordered by field.</summary>
    public List<KeyValuePair<string, string>> HashGetAll(string key) =>
        LiveOfKind(key, EntryKind.Hash)?.Fields.All() ?? [];

    // ---------------------------------------------------------------- lists

    /// <summary>LPUSH/RPUSH: adds values to the head or tail of a list.</summary>
    /// <returns>The list length afterwards.</returns>
    public int Push(string key, IReadOnlyList<string> values, bool left)
    {
        _ = LiveOfKind(key, EntryKind.List); // type check
        var records = new List<string[]>(values.Count);
        foreach (string value in values)
        {
            records.Add([left ? OpLeftPush : OpRightPush, key, value]);
        }

        Write([.. records]);
        return LiveOfKind(key, EntryKind.List)?.Items.Count ?? 0;
    }

    /// <summary>LPOP/RPOP: removes and returns the head or tail of a list, or <c>null</c>.</summary>
    public string? Pop(string key, bool left)
    {
        Entry? entry = LiveOfKind(key, EntryKind.List);
        if (entry is null || entry.Items.Count == 0)
        {
            return null;
        }

        string value = left ? entry.Items[0] : entry.Items[^1];
        Write([left ? OpLeftPop : OpRightPop, key]);
        return value;
    }

    /// <summary>
    /// LRANGE: elements from <paramref name="start"/> to <paramref name="stop"/> inclusive.
    /// Negative indexes count from the end (-1 is the last element).
    /// </summary>
    public List<string> ListRange(string key, long start, long stop)
    {
        Entry? entry = LiveOfKind(key, EntryKind.List);
        if (entry is null)
        {
            return [];
        }

        int count = entry.Items.Count;
        long from = start < 0 ? Math.Max(0, count + start) : start;
        long to = stop < 0 ? count + stop : Math.Min(stop, count - 1);
        var result = new List<string>();
        for (long i = from; i <= to; i++)
        {
            result.Add(entry.Items[(int)i]);
        }

        return result;
    }

    // --------------------------------------------------------- transactions

    /// <summary>BEGIN: opens a transaction.</summary>
    public void Begin()
    {
        if (InTransaction)
        {
            throw new CommandException("ERR transaction already in progress");
        }

        _snapshot = _index.Clone(entry => entry.Clone());
        _pendingRecords = [];
    }

    /// <summary>COMMIT: writes every buffered change to disk as one atomic batch.</summary>
    public void Commit()
    {
        List<string[]> records = _pendingRecords
            ?? throw new CommandException("ERR no transaction in progress");
        _log?.Append(records);
        _pendingRecords = null;
        _snapshot = null;
    }

    /// <summary>ABORT: discards every change made since BEGIN.</summary>
    public void Abort()
    {
        if (!InTransaction)
        {
            throw new CommandException("ERR no transaction in progress");
        }

        _index = _snapshot!;
        _pendingRecords = null;
        _snapshot = null;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        // An uncommitted transaction was never written, so nothing to undo on disk.
        _log?.Dispose();
    }

    // ------------------------------------------------------------- internals

    private static long DefaultClock() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>
    /// Persists <paramref name="records"/> (or buffers them inside a transaction),
    /// then applies them to the in-memory index.
    /// </summary>
    private void Write(params string[][] records)
    {
        if (records.Length == 0)
        {
            return;
        }

        if (_pendingRecords is not null)
        {
            _pendingRecords.AddRange(records);
        }
        else
        {
            _log?.Append(records); // write-ahead: disk first, then memory
        }

        foreach (string[] record in records)
        {
            Apply(record);
        }
    }

    /// <summary>
    /// Applies one log record to memory. Used for live writes and for replay.
    /// Malformed or unknown records are ignored so a damaged log still loads.
    /// </summary>
    private void Apply(string[] r)
    {
        string op = r[0];
        switch (op)
        {
            case OpSet when r.Length == 3:
                _ = _index.Set(r[1], Entry.NewString(r[2]));
                break;

            case OpUpdate when r.Length == 3:
                Entry? str = Live(r[1]);
                if (str?.Kind == EntryKind.String)
                {
                    str.Text = r[2];
                }
                else
                {
                    _ = _index.Set(r[1], Entry.NewString(r[2]));
                }

                break;

            case OpDelete when r.Length == 2:
                _ = _index.Remove(r[1]);
                break;

            case OpExpireAt when r.Length == 3:
                if (Live(r[1]) is Entry target &&
                    long.TryParse(r[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long at))
                {
                    target.ExpiresAtMs = at;
                }

                break;

            case OpHashSet when r.Length == 4:
                _ = GetOrCreate(r[1], EntryKind.Hash).Fields.Set(r[2], r[3]);
                break;

            case OpLeftPush when r.Length == 3:
                GetOrCreate(r[1], EntryKind.List).Items.Insert(0, r[2]);
                break;

            case OpRightPush when r.Length == 3:
                GetOrCreate(r[1], EntryKind.List).Items.Add(r[2]);
                break;

            case OpLeftPop or OpRightPop when r.Length == 2:
                if (Live(r[1]) is { Kind: EntryKind.List } list && list.Items.Count > 0)
                {
                    list.Items.RemoveAt(op == OpLeftPop ? 0 : list.Items.Count - 1);
                    if (list.Items.Count == 0)
                    {
                        _ = _index.Remove(r[1]); // empty lists don't exist
                    }
                }

                break;

            case OpFlush:
                _index.Clear();
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Returns the live entry for <paramref name="key"/>, lazily deleting it from
    /// memory if it has expired. Because expiry times are absolute, replaying the
    /// log later reaches the same verdict, so the deletion needs no log record.
    /// </summary>
    private Entry? Live(string key)
    {
        if (!_index.TryGet(key, out Entry entry))
        {
            return null;
        }

        if (entry.IsExpired(_clock()))
        {
            _ = _index.Remove(key);
            return null;
        }

        return entry;
    }

    /// <summary>Like <see cref="Live"/> but throws WRONGTYPE if the key holds another kind.</summary>
    private Entry? LiveOfKind(string key, EntryKind kind)
    {
        Entry? entry = Live(key);
        return entry is null || entry.Kind == kind
            ? entry
            : throw new CommandException("WRONGTYPE Operation against a key holding the wrong kind of value");
    }

    /// <summary>Returns the live entry of <paramref name="kind"/>, creating (or replacing) it if needed.</summary>
    private Entry GetOrCreate(string key, EntryKind kind)
    {
        Entry? entry = Live(key);
        if (entry?.Kind == kind)
        {
            return entry;
        }

        entry = kind == EntryKind.Hash ? Entry.NewHash() : Entry.NewList();
        _ = _index.Set(key, entry);
        return entry;
    }
}
