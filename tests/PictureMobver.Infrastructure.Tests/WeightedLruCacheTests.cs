using PictureMobver.Infrastructure.Caching;
using PictureMobver.Application.Caching;

namespace PictureMobver.Infrastructure.Tests;

public sealed class WeightedLruCacheTests
{
    [Fact]
    public void EvictsLeastRecentlyUsedEntryWhenByteBudgetIsExceeded()
    {
        var cache = new WeightedLruCache<string, string>(capacity: 10);
        cache.Set("a", "A", weight: 4);
        cache.Set("b", "B", weight: 4);
        Assert.True(cache.TryGet("a", out _));
        cache.Set("c", "C", weight: 4);

        Assert.True(cache.TryGet("a", out var a));
        Assert.Equal("A", a);
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("c", out var c));
        Assert.Equal("C", c);
    }

    [Fact]
    public void ClearRemovesAllEntriesAndResetsCurrentWeight()
    {
        var cache = new WeightedLruCache<string, string>(capacity: 10);
        cache.Set("a", "A", weight: 4);
        cache.Set("b", "B", weight: 3);

        cache.Clear();

        Assert.Equal(0, cache.CurrentWeight);
        Assert.Equal(10, cache.Capacity);
        Assert.False(cache.TryGet("a", out _));
        Assert.False(cache.TryGet("b", out _));
    }

    [Fact]
    public void OversizedReplacementRemovesTheStaleCachedValue()
    {
        var cache = new WeightedLruCache<string, string>(capacity: 8);
        cache.Set("same", "old", weight: 4);

        cache.Set("same", "new", weight: 9);

        Assert.False(cache.TryGet("same", out _));
        Assert.Equal(0, cache.CurrentWeight);
    }

    [Fact]
    public void DoesNotCacheAnEntryLargerThanTheEntireBudget()
    {
        var cache = new WeightedLruCache<string, string>(capacity: 8);
        cache.Set("large", "payload", weight: 9);
        Assert.False(cache.TryGet("large", out _));
    }
}
