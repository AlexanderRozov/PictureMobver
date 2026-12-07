using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Downloads;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ViewerMediaDiskCacheTests
{
    [Fact]
    public async Task ReusesCachedOriginalAndDisposesFilesOnClose()
    {
        var store = new AtomicMediaFileStore();
        var staged = await StageAsync(store, "original");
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
        var store = new AtomicMediaFileStore();
        var first = await StageAsync(store, "1111");
        var second = await StageAsync(store, "2222");
        var third = await StageAsync(store, "3333");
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

    private static async Task<PictureMobver.Application.Gallery.StagedMediaFile> StageAsync(
        AtomicMediaFileStore store, string value)
    {
        await using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(value));
        return await store.StageAsync(input, ".jpg", 1024);
    }
}
