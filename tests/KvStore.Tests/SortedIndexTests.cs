using KvStore.Storage;

namespace KvStore.Tests;

public class SortedIndexTests
{
    [Fact]
    public void SetThenGetReturnsValue()
    {
        var index = new SortedIndex<string>();
        Assert.True(index.Set("k", "v"));
        Assert.True(index.TryGet("k", out string value));
        Assert.Equal("v", value);
    }

    [Fact]
    public void LastWriteWins()
    {
        var index = new SortedIndex<string>();
        index.Set("k", "first");
        Assert.False(index.Set("k", "second"));
        index.TryGet("k", out string value);
        Assert.Equal("second", value);
        Assert.Equal(1, index.Count);
    }

    [Fact]
    public void MissingKeyIsNotFound() =>
        Assert.False(new SortedIndex<int>().TryGet("missing", out _));

    [Fact]
    public void RemoveDeletesOnlyThatKey()
    {
        var index = new SortedIndex<int>();
        index.Set("a", 1);
        index.Set("b", 2);
        index.Set("c", 3);
        Assert.True(index.Remove("b"));
        Assert.False(index.Remove("b"));
        Assert.Equal(["a", "c"], index.All().Select(p => p.Key));
    }

    [Fact]
    public void KeysStaySortedAndGrowPastInitialCapacity()
    {
        var index = new SortedIndex<int>();
        var keys = Enumerable.Range(0, 500).Select(i => $"key{(i * 7919) % 500:D4}").ToList();
        foreach (string key in keys)
        {
            index.Set(key, 0);
        }

        List<string> stored = [.. index.All().Select(p => p.Key)];
        Assert.Equal(500, stored.Count);
        Assert.Equal(stored.Order(StringComparer.Ordinal), stored);
    }

    [Theory]
    [InlineData("b", "d", "b,c,d")]
    [InlineData(null, "c", "a,b,c")]
    [InlineData("d", null, "d,e")]
    [InlineData("bb", "cc", "c")]
    [InlineData("x", "z", "")]
    public void RangeIsInclusiveAndLexicographic(string? start, string? end, string expected)
    {
        var index = new SortedIndex<int>();
        foreach (string key in new[] { "e", "c", "a", "d", "b" })
        {
            index.Set(key, 0);
        }

        string actual = string.Join(',', index.Range(start, end).Select(p => p.Key));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CloneIsIndependent()
    {
        var index = new SortedIndex<string>();
        index.Set("a", "1");
        SortedIndex<string> copy = index.Clone(v => v);
        index.Set("a", "2");
        index.Set("b", "3");
        copy.TryGet("a", out string value);
        Assert.Equal("1", value);
        Assert.Equal(1, copy.Count);
    }
}
