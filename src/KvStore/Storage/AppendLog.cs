using System.Text;

namespace KvStore.Storage;

/// <summary>
/// The append-only log file (<c>data.db</c>) that makes the store durable.
/// </summary>
/// <remarks>
/// <para>
/// Each record is one line: tab-separated fields, with backslash, tab, CR and LF
/// escaped so any value can be stored. Records are only ever appended, and every
/// append is flushed to the physical disk before the command reports success.
/// </para>
/// <para>
/// A group of records that must apply all-or-nothing (a COMMIT or an MSET) is
/// framed by <see cref="BatchBegin"/> and <see cref="BatchEnd"/> marker lines.
/// On replay, a batch with no end marker (the program crashed mid-write) is dropped,
/// and a final line without a trailing newline (a torn write) is truncated away.
/// </para>
/// </remarks>
internal sealed class AppendLog : IDisposable
{
    /// <summary>Marker line that opens an atomic batch.</summary>
    public const string BatchBegin = "#BATCH";

    /// <summary>Marker line that closes an atomic batch.</summary>
    public const string BatchEnd = "#END";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly FileStream _stream;

    private AppendLog(FileStream stream) => _stream = stream;

    /// <summary>
    /// Opens (creating if needed) the log at <paramref name="path"/> and returns the
    /// complete records it contains, in order, for replay.
    /// </summary>
    public static AppendLog Open(string path, out List<string[]> records)
    {
        var stream = new FileStream(
            path,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);

        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);

        // Drop a torn trailing line so later appends start on a clean line.
        int validLength = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        if (validLength < bytes.Length)
        {
            stream.SetLength(validLength);
        }

        stream.Seek(0, SeekOrigin.End);
        records = ParseRecords(Utf8.GetString(bytes, 0, validLength));
        return new AppendLog(stream);
    }

    /// <summary>
    /// Appends <paramref name="records"/> and flushes them to disk. More than one
    /// record is written as an atomic batch.
    /// </summary>
    public void Append(IReadOnlyList<string[]> records)
    {
        if (records.Count == 0)
        {
            return;
        }

        var sb = new StringBuilder();
        bool batch = records.Count > 1;
        if (batch)
        {
            sb.Append(BatchBegin).Append('\n');
        }

        foreach (string[] record in records)
        {
            sb.Append(Encode(record)).Append('\n');
        }

        if (batch)
        {
            sb.Append(BatchEnd).Append('\n');
        }

        _stream.Write(Utf8.GetBytes(sb.ToString()));
        _stream.Flush(flushToDisk: true);
    }

    /// <inheritdoc/>
    public void Dispose() => _stream.Dispose();

    /// <summary>Encodes one record as a single line (without the newline).</summary>
    internal static string Encode(string[] fields)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < fields.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('\t');
            }

            foreach (char c in fields[i])
            {
                _ = c switch
                {
                    '\\' => sb.Append("\\\\"),
                    '\t' => sb.Append("\\t"),
                    '\n' => sb.Append("\\n"),
                    '\r' => sb.Append("\\r"),
                    _ => sb.Append(c),
                };
            }
        }

        return sb.ToString();
    }

    /// <summary>Decodes one line produced by <see cref="Encode"/>.</summary>
    internal static string[] Decode(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\t')
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else if (c == '\\' && i + 1 < line.Length)
            {
                i++;
                current.Append(line[i] switch
                {
                    't' => '\t',
                    'n' => '\n',
                    'r' => '\r',
                    char other => other,
                });
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return [.. fields];
    }

    /// <summary>Splits log text into records, keeping only fully-written batches.</summary>
    private static List<string[]> ParseRecords(string text)
    {
        var records = new List<string[]>();
        List<string[]>? pendingBatch = null;

        foreach (string line in text.Split('\n'))
        {
            if (line.Length == 0)
            {
                continue;
            }

            if (line == BatchBegin)
            {
                // A new batch start without an end means the previous one was torn.
                pendingBatch = [];
            }
            else if (line == BatchEnd)
            {
                if (pendingBatch is not null)
                {
                    records.AddRange(pendingBatch);
                    pendingBatch = null;
                }
            }
            else
            {
                (pendingBatch ?? records).Add(Decode(line));
            }
        }

        return records;
    }
}
