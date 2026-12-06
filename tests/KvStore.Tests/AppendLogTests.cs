using System.Text;

using KvStore.Storage;

namespace KvStore.Tests;

public sealed class AppendLogTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"kvstore-log-{Guid.NewGuid():N}.db");

    public void Dispose() => File.Delete(_path);

    [Theory]
    [InlineData("plain")]
    [InlineData("tab\there")]
    [InlineData("new\nline\r\n")]
    [InlineData(@"back\slash\t")]
    [InlineData("")]
    public void EncodeDecodeRoundTrips(string value)
    {
        string[] record = ["SET", "key", value];
        Assert.Equal(record, AppendLog.Decode(AppendLog.Encode(record)));
    }

    [Fact]
    public void RecordsSurviveReopen()
    {
        using (AppendLog log = AppendLog.Open(_path, out _))
        {
            log.Append([["SET", "a", "1"]]);
            log.Append([["SET", "b", "2"], ["SET", "c", "3"]]);
        }

        using AppendLog reopened = AppendLog.Open(_path, out List<string[]> records);
        Assert.Equal(3, records.Count);
        Assert.Equal(["SET", "c", "3"], records[2]);
    }

    [Fact]
    public void TornTrailingLineIsDiscarded()
    {
        File.WriteAllText(_path, "SET\ta\t1\nSET\tb\t2", Encoding.UTF8);

        using (AppendLog log = AppendLog.Open(_path, out List<string[]> records))
        {
            Assert.Single(records);
            log.Append([["SET", "c", "3"]]);
        }

        using AppendLog again = AppendLog.Open(_path, out List<string[]> after);
        Assert.Equal(["a", "c"], after.Select(r => r[1]));
    }

    [Fact]
    public void UnfinishedBatchIsDiscarded()
    {
        File.WriteAllText(_path, "SET\ta\t1\n#BATCH\nSET\tb\t2\n", Encoding.UTF8);
        using AppendLog log = AppendLog.Open(_path, out List<string[]> records);
        Assert.Equal(["a"], records.Select(r => r[1]));
    }
}
