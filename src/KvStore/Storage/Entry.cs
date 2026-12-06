namespace KvStore.Storage;

/// <summary>The kind of value a key holds.</summary>
internal enum EntryKind
{
    /// <summary>A plain string (also used for counters).</summary>
    String,

    /// <summary>A hash map of field to value.</summary>
    Hash,

    /// <summary>An ordered list of strings.</summary>
    List,
}

/// <summary>A value stored under one key, plus its optional expiry time.</summary>
internal sealed class Entry
{
    private Entry(EntryKind kind) => Kind = kind;

    /// <summary>Gets the kind of value held.</summary>
    public EntryKind Kind { get; }

    /// <summary>Gets or sets the string value (only for <see cref="EntryKind.String"/>).</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>Gets the fields (only for <see cref="EntryKind.Hash"/>).</summary>
    public SortedIndex<string> Fields { get; private init; } = null!;

    /// <summary>Gets the elements (only for <see cref="EntryKind.List"/>).</summary>
    public List<string> Items { get; private init; } = null!;

    /// <summary>Gets or sets the absolute expiry time in Unix milliseconds, or <c>null</c> for none.</summary>
    public long? ExpiresAtMs { get; set; }

    /// <summary>Creates a string entry.</summary>
    public static Entry NewString(string text) => new(EntryKind.String) { Text = text };

    /// <summary>Creates an empty hash entry.</summary>
    public static Entry NewHash() => new(EntryKind.Hash) { Fields = new SortedIndex<string>() };

    /// <summary>Creates an empty list entry.</summary>
    public static Entry NewList() => new(EntryKind.List) { Items = [] };

    /// <summary>Returns <c>true</c> if this entry has expired at <paramref name="nowMs"/>.</summary>
    public bool IsExpired(long nowMs) => ExpiresAtMs is long at && at <= nowMs;

    /// <summary>Creates a deep copy (used to snapshot state when a transaction begins).</summary>
    public Entry Clone() => new(Kind)
    {
        Text = Text,
        Fields = Kind == EntryKind.Hash ? Fields.Clone(v => v) : null!,
        Items = Kind == EntryKind.List ? [.. Items] : null!,
        ExpiresAtMs = ExpiresAtMs,
    };
}
