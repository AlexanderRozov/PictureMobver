using PictureMobver.Infrastructure.Caching;
using PictureMobver.Application.Gallery;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ViewerMediaDiskCacheTests
{
    [Fact]
    public async Task ReusesCachedOriginalAndDisposesFilesOnClose()
    {
        using var store = new ViewerCacheIsolatedMediaFileStore();
        var staged = await store.CreateStagedAsync("original");
        var cache = new ViewerMediaDiskCache(store, 1024);
        var key = new ViewerMediaCacheKey("danbooru", 123, 0);

        await cache.StoreAsync(key, new CachedViewerMedia(staged, IsLocal: false, IsSample: false));

        Assert.True(cache.TryGet(key, out var cached));
        Assert.Equal(staged.Path, cached.File.Path);
        Assert.False(cached.IsLocal);
        Assert.Equal(1, cache.Count);

        await cache.DisposeAsync();

        Assert.False(File.Exists(staged.Path));
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.CurrentBytes);
    }

    [Fact]
    public async Task EvictsLeastRecentlyUsedOriginalWhenDiskBudgetIsExceeded()
    {
        using var store = new ViewerCacheIsolatedMediaFileStore();
        var first = await store.CreateStagedAsync("1111");
        var second = await store.CreateStagedAsync("2222");
        var third = await store.CreateStagedAsync("3333");
        var cache = new ViewerMediaDiskCache(store, capacityBytes: 8);
        var firstKey = new ViewerMediaCacheKey("danbooru", 1, 0);
        var secondKey = new ViewerMediaCacheKey("danbooru", 2, 0);
        var thirdKey = new ViewerMediaCacheKey("danbooru", 3, 0);

        await cache.StoreAsync(firstKey, new CachedViewerMedia(first, false, false));
        await cache.StoreAsync(secondKey, new CachedViewerMedia(second, false, false));
        Assert.True(cache.TryGet(firstKey, out _));
        await cache.StoreAsync(thirdKey, new CachedViewerMedia(third, false, false));

        Assert.True(cache.TryGet(firstKey, out _));
        Assert.False(cache.TryGet(secondKey, out _));
        Assert.True(cache.TryGet(thirdKey, out _));
        Assert.False(File.Exists(second.Path));

        await cache.DisposeAsync();
        Assert.False(File.Exists(first.Path));
        Assert.False(File.Exists(third.Path));
    }


    [Fact]
    public async Task ActiveOriginalIsNotEvictedByPrefetchWhenDiskBudgetIsExceeded()
    {
        using var store = new ViewerCacheIsolatedMediaFileStore();
        var active = await store.CreateStagedAsync("123456");
        var prefetched = await store.CreateStagedAsync("abcdef");
        var cache = new ViewerMediaDiskCache(store, capacityBytes: 8);
        var activeKey = new ViewerMediaCacheKey("danbooru", 1, 0);
        var prefetchedKey = new ViewerMediaCacheKey("danbooru", 2, 0);

        await cache.StoreAsync(activeKey, new CachedViewerMedia(active, false, false));
        await cache.SetActiveAsync(activeKey);
        await cache.StoreAsync(prefetchedKey, new CachedViewerMedia(prefetched, false, false));

        Assert.True(cache.TryGet(activeKey, out var cachedActive));
        Assert.Equal(active.Path, cachedActive.File.Path);
        Assert.False(cache.TryGet(prefetchedKey, out _));
        Assert.True(File.Exists(active.Path));
        Assert.False(File.Exists(prefetched.Path));

        await cache.SetActiveAsync(null);
        await cache.DisposeAsync();
        Assert.False(File.Exists(active.Path));
    }
    
}
