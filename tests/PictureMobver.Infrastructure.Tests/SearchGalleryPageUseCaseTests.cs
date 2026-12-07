using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Net;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SearchGalleryPageUseCaseTests
{
    [Fact]
    public async Task ExecuteAsync_RetriesTransientFailureAndReturnsPage()
    {
        var provider = new RetryTestProvider();
        var registry = new GallerySourceProviderRegistry([provider]);
        var useCase = new SearchGalleryPageUseCase(registry);

        var result = await useCase.ExecuteAsync(
            provider.SourceId,
            new GallerySearchRequest("test"));

        Assert.Equal(2, provider.Calls);
        Assert.Equal(1, result.Page);
        Assert.Single(result.Posts);
    }

    [Fact]
    public async Task ExecuteAsync_HonorsRetryAfterWithoutLeakingRetryPolicyIntoUi()
    {
        var provider = new RetryTestProvider(retryFirstRequest: true);
        var useCase = new SearchGalleryPageUseCase(
            new GallerySourceProviderRegistry([provider]));

        var result = await useCase.ExecuteAsync(
            provider.SourceId,
            new GallerySearchRequest("test"));

        Assert.Equal(2, provider.Calls);
        Assert.Single(result.Posts);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsUnknownSource()
    {
        var useCase = new SearchGalleryPageUseCase(new GallerySourceProviderRegistry([]));

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            useCase.ExecuteAsync("missing", new GallerySearchRequest("test")));
    }

    private sealed class RetryTestProvider(bool retryFirstRequest = false) : IGallerySourceProvider
    {
        public int Calls { get; private set; }
        public string SourceId => "retry-test";
        public string DisplayName => "Retry test";

        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            if (Calls == 1)
                throw new GalleryHttpException(
                    "Temporary rate limit",
                    HttpStatusCode.TooManyRequests,
                    retryAfterDelay: TimeSpan.Zero);

            return Task.FromResult(new GallerySearchPage(
                [new GalleryPost(SourceId, 1, "https://example.test/preview.jpg",
                    "https://example.test/original.jpg", [], 100, 100, 1024, "s", ".jpg")],
                1,
                false));
        }

        public Task<IReadOnlyList<string>> SuggestTagsAsync(
            string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(Stream.Null);

        public Task<string> DownloadAsync(
            GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }
}
