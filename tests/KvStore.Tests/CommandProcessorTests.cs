using KvStore.Cli;
using KvStore.Storage;

namespace KvStore.Tests;

public sealed class CommandProcessorTests : IDisposable
{
    private readonly Database _db = Database.InMemory();
    private readonly CommandProcessor _cli;

    public CommandProcessorTests() => _cli = new CommandProcessor(_db);

    public void Dispose() => _db.Dispose();

    /// <summary>Runs a command and joins its output lines with '|'.</summary>
    private string Run(string line) => string.Join('|', _cli.Execute(line).Lines);

    [Fact]
    public void SetAndGet()
    {
        Assert.Equal("OK", Run("SET k v"));
        Assert.Equal("v", Run("GET k"));
        Assert.Equal("OK", Run("set k v2"));
        Assert.Equal("v2", Run("get k"));
    }

    [Fact]
    public void GetMissingPrintsEmptyLine()
    {
        Assert.Equal([string.Empty], _cli.Execute("GET nope").Lines);
    }

    [Fact]
    public void QuotedValuesAndEmptyStrings()
    {
        Run("SET \"my key\" \"hello world\"");
        Assert.Equal("hello world", Run("GET \"my key\""));
        Run("SET e \"\"");
        Assert.Equal("1", Run("EXISTS e"));
    }

    [Fact]
    public void DelAndExists()
    {
        Run("SET k v");
        Assert.Equal("1", Run("EXISTS k"));
        Assert.Equal("1", Run("DEL k"));
        Assert.Equal("0", Run("DEL k"));
        Assert.Equal("0", Run("EXISTS k"));
    }

    [Fact]
    public void MsetAndMget()
    {
        Assert.Equal("OK", Run("MSET a 1 b 2"));
        Assert.Equal("2|1|(nil)", Run("MGET b a z"));
    }

    [Fact]
    public void RangeWithOpenBounds()
    {
        Run("MSET a 1 b 2 c 3 d 4 e 5");
        Assert.Equal("b|c|d|END", Run("RANGE b d"));
        Assert.Equal("a|b|c|END", Run("RANGE \"\" c"));
        Assert.Equal("d|e|END", Run("RANGE d \"\""));
    }

    [Fact]
    public void ExpireAndTtl()
    {
        Run("SET k v");
        Assert.Equal("1", Run("EXPIRE k 100"));
        Assert.Equal("100", Run("TTL k"));
        Assert.Equal("-2", Run("TTL missing"));
        Assert.Equal("0", Run("EXPIRE missing 5"));
    }

    [Fact]
    public void Transactions()
    {
        Assert.Equal("OK", Run("BEGIN"));
        Run("SET k v");
        Assert.Equal("v", Run("GET k"));
        Assert.Equal("OK", Run("ABORT"));
        Assert.Equal(string.Empty, Run("GET k"));
        Assert.StartsWith("ERR", Run("COMMIT"), StringComparison.Ordinal);
    }

    [Fact]
    public void Hashes()
    {
        Assert.Equal("1", Run("HSET h f1 v1"));
        Assert.Equal("1", Run("HSET h f2 v2"));
        Assert.Equal("0", Run("HSET h f1 v1b"));
        Assert.Equal("v1b", Run("HGET h f1"));
        Assert.Equal("f1|v1b|f2|v2|END", Run("HGETALL h"));
    }

    [Fact]
    public void Lists()
    {
        Assert.Equal("1", Run("LPUSH l item1"));
        Assert.Equal("2", Run("RPUSH l item2"));
        Assert.Equal("3", Run("LPUSH l item3"));
        Assert.Equal("item3|item1|item2|END", Run("LRANGE l 0 -1"));
        Assert.Equal("item3", Run("LPOP l"));
        Assert.Equal("item2", Run("RPOP l"));
    }

    [Fact]
    public void Counters()
    {
        Assert.Equal("1", Run("INCR c"));
        Assert.Equal("2", Run("INCR c"));
        Assert.Equal("1", Run("DECR c"));
        Assert.Equal("-1", Run("DECR new"));
    }

    [Fact]
    public void FlushDb()
    {
        Run("MSET a 1 b 2");
        Assert.Equal("OK", Run("FLUSHDB"));
        Assert.Equal("0", Run("EXISTS a b"));
    }

    [Fact]
    public void ExitStopsTheLoop() => Assert.True(_cli.Execute("EXIT").Exit);

    [Fact]
    public void BlankLineProducesNoOutput() => Assert.Empty(_cli.Execute("   ").Lines);

    [Theory]
    [InlineData("NOPE")]
    [InlineData("GET")]
    [InlineData("GET a b")]
    [InlineData("MSET a")]
    [InlineData("EXPIRE k soon")]
    [InlineData("SET \"unterminated")]
    public void BadInputReturnsError(string line) =>
        Assert.StartsWith("ERR", Run(line), StringComparison.Ordinal);

    [Fact]
    public void WrongTypeReturnsError()
    {
        Run("SET s v");
        Assert.StartsWith("WRONGTYPE", Run("LPUSH s x"), StringComparison.Ordinal);
    }
}
