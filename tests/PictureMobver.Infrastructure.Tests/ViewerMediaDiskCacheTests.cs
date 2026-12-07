using PictureMobver.Application.Gallery;
using PictureMobver.Infrastructure.Caching;
using System.Security.Cryptography;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ViewerMediaDiskCacheTests
{
    [Fact]
    public async Task ReusesCachedOriginalAndDisposesFilesOnClose()
    {
        using var store = new IsolatedMediaFileStore();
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
        using var store = new IsolatedMediaFileStore();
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

    private sealed class IsolatedMediaFileStore : IMediaFileStore, IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "PictureMobverViewerCacheTests", Guid.NewGuid().ToString("N"));

        public async Task<StagedMediaFile> CreateStagedAsync(string value)
        {
            Directory.CreateDirectory(_root);
            var bytes = Encoding.UTF8.GetBytes(value);
            var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".jpg.part");
            await File.WriteAllBytesAsync(path, bytes);
            return new StagedMediaFile(path, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)), "jpg");
        }

        public Task<StagedMediaFile> StageAsync(Stream source, string? extension, long maxBytes, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> SaveAtomicallyAsync(string requestedPath, Stream source, long expectedLength, string expectedSha256, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteStagedAsync(string stagedPath)
        {
            var fullPath = Path.GetFullPath(stagedPath);
            var root = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to delete outside the isolated test directory.");
            if (File.Exists(fullPath)) File.Delete(fullPath);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
