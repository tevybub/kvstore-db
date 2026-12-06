using KvStore.Storage;

namespace KvStore.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"kvstore-db-{Guid.NewGuid():N}.db");
    private long _now = 1_000_000;

    public void Dispose() => File.Delete(_path);

    /// <summary>Opens the database at the test path with a controllable clock.</summary>
    private Database Open() => Database.Open(_path, () => _now);

    [Fact]
    public void CreatesDataFile()
    {
        using Database db = Open();
        db.Set("k", "v");
        Assert.True(File.Exists(_path));
    }

    [Fact]
    public void ValuesPersistAcrossRestart()
    {
        using (Database db = Open())
        {
            db.Set("k", "old");
            db.Set("k", "new");
            db.Set("gone", "x");
            db.Delete(["gone"]);
            db.IncrementBy("n", 5);
            db.HashSet("h", [new("f", "v")]);
            db.Push("l", ["a", "b"], left: false);
            db.Pop("l", left: true);
        }

        using Database reopened = Open();
        Assert.Equal("new", reopened.Get("k"));
        Assert.Null(reopened.Get("gone"));
        Assert.Equal("5", reopened.Get("n"));
        Assert.Equal("v", reopened.HashGet("h", "f"));
        Assert.Equal(["b"], reopened.ListRange("l", 0, -1));
    }

    [Fact]
    public void ExpiryIsEnforcedAndPersisted()
    {
        using (Database db = Open())
        {
            db.Set("k", "v");
            Assert.True(db.Expire("k", 10));
            Assert.False(db.Expire("missing", 10));
            Assert.Equal(10, db.TimeToLive("k"));
            _now += 9_500;
            Assert.Equal(1, db.TimeToLive("k"));
        }

        using (Database db = Open())
        {
            Assert.Equal("v", db.Get("k")); // still alive after restart
            _now += 600;
            Assert.Null(db.Get("k"));
            Assert.Equal(-2, db.TimeToLive("k"));
        }
    }

    [Fact]
    public void TtlWithoutExpiryIsMinusOne()
    {
        using Database db = Open();
        db.Set("k", "v");
        Assert.Equal(-1, db.TimeToLive("k"));
    }

    [Fact]
    public void SetClearsTtlButIncrKeepsIt()
    {
        using Database db = Open();
        db.Set("a", "1");
        db.Expire("a", 5);
        db.IncrementBy("a", 1);
        Assert.Equal(5, db.TimeToLive("a"));
        db.Set("a", "1");
        Assert.Equal(-1, db.TimeToLive("a"));
    }

    [Fact]
    public void KeyRecreatedAfterExpiryReplaysCorrectly()
    {
        using (Database db = Open())
        {
            db.Push("l", ["old"], left: true);
            db.Expire("l", 1);
            _now += 2_000;
            db.Push("l", ["new"], left: true);
        }

        using Database reopened = Open();
        Assert.Equal(["new"], reopened.ListRange("l", 0, -1));
        Assert.Equal(-1, reopened.TimeToLive("l"));
    }

    [Fact]
    public void AbortRollsBackAndCommitPersists()
    {
        using (Database db = Open())
        {
            db.Set("keep", "1");
            db.Begin();
            db.Set("temp", "x");
            db.Delete(["keep"]);
            Assert.Equal("x", db.Get("temp")); // read-your-writes
            db.Abort();
            Assert.Null(db.Get("temp"));
            Assert.Equal("1", db.Get("keep"));

            db.Begin();
            db.Set("saved", "y");
            db.Commit();
        }

        using Database reopened = Open();
        Assert.Equal("y", reopened.Get("saved"));
        Assert.Equal("1", reopened.Get("keep"));
    }

    [Fact]
    public void UncommittedTransactionIsLostOnRestart()
    {
        using (Database db = Open())
        {
            db.Begin();
            db.Set("k", "v");
        }

        using Database reopened = Open();
        Assert.Null(reopened.Get("k"));
    }

    [Fact]
    public void TransactionMisuseIsAnError()
    {
        using Database db = Open();
        Assert.Throws<CommandException>(db.Commit);
        Assert.Throws<CommandException>(db.Abort);
        db.Begin();
        Assert.Throws<CommandException>(db.Begin);
    }

    [Fact]
    public void FlushRemovesEverythingDurably()
    {
        using (Database db = Open())
        {
            db.MultiSet([new("a", "1"), new("b", "2")]);
            db.FlushAll();
            db.Set("c", "3");
        }

        using Database reopened = Open();
        Assert.Equal(["c"], reopened.Range(null, null));
    }

    [Fact]
    public void RangeSkipsExpiredKeys()
    {
        using Database db = Open();
        db.MultiSet([new("a", "1"), new("b", "2"), new("c", "3")]);
        db.Expire("b", 1);
        _now += 1_000;
        Assert.Equal(["a", "c"], db.Range(null, null));
    }

    [Fact]
    public void WrongTypeIsRejected()
    {
        using Database db = Open();
        db.Set("s", "v");
        Assert.Throws<CommandException>(() => db.Push("s", ["x"], left: true));
        Assert.Throws<CommandException>(() => db.HashGet("s", "f"));
        db.HashSet("h", [new("f", "v")]);
        Assert.Throws<CommandException>(() => db.Get("h"));
    }

    [Fact]
    public void IncrementRejectsNonIntegers()
    {
        using Database db = Open();
        db.Set("s", "abc");
        Assert.Throws<CommandException>(() => db.IncrementBy("s", 1));
        db.Set("max", long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Throws<CommandException>(() => db.IncrementBy("max", 1));
    }

    [Theory]
    [InlineData(0, -1, "c,a,b")]
    [InlineData(1, 1, "a")]
    [InlineData(-2, -1, "a,b")]
    [InlineData(0, 100, "c,a,b")]
    [InlineData(5, 10, "")]
    public void ListRangeHandlesIndexes(long start, long stop, string expected)
    {
        using Database db = Open();
        db.Push("l", ["a"], left: true);
        db.Push("l", ["b"], left: false);
        db.Push("l", ["c"], left: true);
        Assert.Equal(expected, string.Join(',', db.ListRange("l", start, stop)));
    }
}
