using System.Security.Cryptography;
using PictureMobver.App;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Caching;
using Xunit;

namespace PictureMobver.App.Tests;

public sealed class GalleryViewerMediaSessionTests
{
    [Fact]
    public async Task LoadOriginalPreservesUnknownProviderMediaCount()
    {
        using var store = new TemporaryMediaFileStore();
        var provider = new StubGalleryProvider { MediaCount = null };
        var session = new GalleryViewerMediaSession(
            new GallerySourceProviderRegistry([provider]), store,
            new ViewerMediaDiskCache(store, capacityBytes: 1024));
        var post = new GalleryPost(
            "test", 43, "https://example.test/preview.jpg", "https://example.test/original.jpg",
            [], 640, 480, 123, null, ".jpg");

        var result = await session.LoadOriginalAsync(
            post, 0, new Dictionary<(string SourceId, long Id), LocalGalleryFile>(),
            useCache: true, cancellationToken: CancellationToken.None);

        Assert.Null(result.MediaCount);
        Assert.NotNull(result.Original);
        await session.DisposeAsync();
    }

    [Fact]
    public async Task LoadOriginalReturnsOutOfRangeAsAcquisitionOutcome()
    {
        using var store = new TemporaryMediaFileStore();
        var provider = new StubGalleryProvider
        {
            ReadError = new InvalidDataException("No image at index 2.")
        };
        var session = new GalleryViewerMediaSession(
            new GallerySourceProviderRegistry([provider]), store,
            new ViewerMediaDiskCache(store, capacityBytes: 1024));
        var post = new GalleryPost(
            "test", 44, "https://example.test/preview.jpg", "https://example.test/original.jpg",
            [], 640, 480, 123, null, ".jpg");

        var result = await session.LoadOriginalAsync(
            post, 2, new Dictionary<(string SourceId, long Id), LocalGalleryFile>(),
            useCache: true, cancellationToken: CancellationToken.None);

        Assert.Null(result.Original);
        Assert.True(result.IsOutOfRange);
        await session.DisposeAsync();
    }

    [Fact]
    public async Task PrefetchIsReusedByLoadAndDisposedWithSession()
    {
        using var store = new TemporaryMediaFileStore();
        var provider = new StubGalleryProvider();
        var cache = new ViewerMediaDiskCache(store, capacityBytes: 1024);
        var session = new GalleryViewerMediaSession(
            new GallerySourceProviderRegistry([provider]), store, cache);
        var post = new GalleryPost(
            "test", 42, "https://example.test/preview.jpg", "https://example.test/original.jpg",
            [], 640, 480, 123, null, ".jpg");
        var localFiles = new Dictionary<(string SourceId, long Id), LocalGalleryFile>();

        var prefetched = await session.StartPrefetchNextAsync(post, 0, localFiles);
        Assert.NotNull(prefetched);
        Assert.Equal(1, provider.OpenCount);

        var loaded = await session.LoadOriginalAsync(
            post, 0, localFiles, useCache: true, cancellationToken: CancellationToken.None);

        Assert.Equal<int?>(1, loaded.MediaCount);
        Assert.NotNull(loaded.Original);
        Assert.True(loaded.Original!.CacheHit);
        Assert.True(loaded.Original.IsCached);
        Assert.Equal(prefetched!.Path, loaded.Original.File.Path);
        Assert.Equal(1, provider.OpenCount);

        await session.DisposeAsync();
        Assert.False(File.Exists(prefetched.Path));
    }

    private sealed class StubGalleryProvider : IGallerySourceProvider
    {
        private static readonly byte[] Payload = [1, 2, 3, 4, 5];
        public string SourceId => "test";
        public string DisplayName => "Test";
        public int OpenCount { get; private set; }
        public int? MediaCount { get; init; } = 1;
        public Exception? ReadError { get; init; }

        public Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
            Task.FromResult(MediaCount);

        public Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
        {
            OpenCount++;
            if (ReadError is not null)
                throw ReadError;
            return Task.FromResult<Stream>(new MemoryStream(Payload, writable: false));
        }

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class TemporaryMediaFileStore : IMediaFileStore, IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"picturemobver-viewer-{Guid.NewGuid():N}");

        public async Task<StagedMediaFile> StageAsync(
            Stream source, string? extension, long maxBytes, CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(_directory);
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer, cancellationToken);
            if (buffer.Length > maxBytes)
                throw new InvalidDataException("Test media exceeds the configured limit.");

            var bytes = buffer.ToArray();
            var path = Path.Combine(_directory, $"{Guid.NewGuid():N}{extension ?? ".bin"}");
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            return new StagedMediaFile(path, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)), extension ?? ".bin");
        }

        public Task<string> SaveAtomicallyAsync(
            string requestedPath, Stream source, long expectedLength, string expectedSha256,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteStagedAsync(string stagedPath)
        {
            if (File.Exists(stagedPath))
                File.Delete(stagedPath);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }
}
