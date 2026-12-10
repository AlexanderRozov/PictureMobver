using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryViewerMediaAcquisitionServiceTests
{
    [Fact]
    public async Task StageOriginalAsync_RetriesTransientProviderFailure()
    {
        var provider = new RetryingProvider();
        var service = new GalleryViewerMediaAcquisitionService(
            new GallerySourceProviderRegistry([provider]),
            new InMemoryMediaFileStore());
        var post = new GalleryPost(
            "test", 42, "https://example.test/preview.jpg", "https://example.test/original.jpg",
            [], 640, 480, 123, null, ".jpg");

        var result = await service.StageOriginalAsync(
            post, 0, new Dictionary<(string SourceId, long Id), LocalGalleryFile>());

        Assert.Equal(2, provider.OpenAttempts);
        Assert.False(result.IsLocal);
        Assert.Equal(5, result.File.ByteLength);
    }

    private sealed class RetryingProvider : IGallerySourceProvider
    {
        public int OpenAttempts { get; private set; }
        public string SourceId => "test";
        public string DisplayName => "Test";

        public Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(1);

        public Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
        {
            OpenAttempts++;
            if (OpenAttempts == 1)
                throw new HttpRequestException("temporary upstream failure", null, System.Net.HttpStatusCode.ServiceUnavailable);
            return Task.FromResult<Stream>(new MemoryStream([1, 2, 3, 4, 5]));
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

    private sealed class InMemoryMediaFileStore : IMediaFileStore
    {
        public async Task<StagedMediaFile> StageAsync(
            Stream source, string? extension, long maxBytes, CancellationToken cancellationToken = default)
        {
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer, cancellationToken);
            Assert.InRange(buffer.Length, 1, maxBytes);
            return new StagedMediaFile(
                "staged-test.jpg", buffer.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buffer.ToArray())),
                extension?.TrimStart('.') ?? "jpg");
        }

        public Task<string> SaveAtomicallyAsync(
            string requestedPath, Stream source, long expectedLength, string expectedSha256,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteStagedAsync(string stagedPath) => Task.CompletedTask;
    }
}
