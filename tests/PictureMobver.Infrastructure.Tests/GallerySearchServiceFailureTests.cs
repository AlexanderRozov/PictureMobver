using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GallerySearchServiceFailureTests
{
    [Fact]
    public async Task SearchAsync_ContinuesWithOtherProvidersWhenOneProviderFails()
    {
        var failedProvider = new SearchFailureTestProvider("broken", "Broken source", failSearch: true);
        var healthyProvider = new SearchFailureTestProvider("healthy", "Healthy source", failSearch: false);
        var providers = new GallerySourceProviderRegistry([failedProvider, healthyProvider]);
        var service = new GallerySearchService(new SearchGalleryPageUseCase(providers));

        var result = await service.SearchAsync(
            [failedProvider, healthyProvider],
            GallerySearchCriteria.Empty,
            new GallerySearchOptions(Page: 1, PageSize: 20, SafetyPageLimit: 1, PageConcurrency: 1));

        Assert.Equal(2, result.Sources.Count);
        Assert.Contains(result.Sources[0].IncompleteReasons,
            reason => reason.Contains("Broken source", StringComparison.Ordinal));
        Assert.Empty(result.Sources[1].IncompleteReasons);
        Assert.Equal("healthy", result.Sources[1].SourceId);
        Assert.Equal(1, healthyProvider.SearchCalls);
    }


    [Fact]
    public async Task SearchAsync_KeepsPostsCollectedBeforeProviderFailure()
    {
        var partialProvider = new SearchFailureTestProvider(
            "partial", "Partial source", failSearch: false, failAfterFirstPage: true);
        var providers = new GallerySourceProviderRegistry([partialProvider]);
        var service = new GallerySearchService(new SearchGalleryPageUseCase(providers));

        var result = await service.SearchAsync(
            [partialProvider],
            GallerySearchCriteria.Empty,
            new GallerySearchOptions(Page: 1, PageSize: 20, SafetyPageLimit: 3, PageConcurrency: 1));

        var source = Assert.Single(result.Sources);
        Assert.Single(source.Posts);
        Assert.Contains(source.IncompleteReasons,
            reason => reason.Contains("page 2", StringComparison.Ordinal));
    }

    private sealed class SearchFailureTestProvider(
        string sourceId,
        string displayName,
        bool failSearch,
        bool failAfterFirstPage = false) : IGallerySourceProvider
    {
        public string SourceId { get; } = sourceId;
        public string DisplayName { get; } = displayName;
        public int SearchCalls { get; private set; }

        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request,
            CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            if (failSearch || (failAfterFirstPage && request.Page > 1))
                throw new InvalidOperationException("Simulated provider failure.");

            if (failAfterFirstPage)
            {
                var post = new GalleryPost(
                    SourceId, 101, "https://example.test/preview.jpg",
                    "https://example.test/image.jpg", [], 640, 480, 1024, "safe", ".jpg");
                return Task.FromResult(new GallerySearchPage([post], request.Page, HasMore: true));
            }

            return Task.FromResult(new GallerySearchPage([], request.Page, HasMore: false));
        }

        public Task<IReadOnlyList<string>> SuggestTagsAsync(
            string prefix,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Stream> OpenReadAsync(
            Uri mediaUri,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream());

        public Task<int?> GetViewerMediaCountAsync(
            GalleryPost post,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(1);

        public Task<Stream> OpenViewerReadAsync(
            GalleryPost post,
            int mediaIndex,
            CancellationToken cancellationToken = default) =>
            mediaIndex == 0
                ? OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken)
                : throw new ArgumentOutOfRangeException(nameof(mediaIndex));

        public Task<string> DownloadAsync(
            GalleryPost post,
            string destinationDirectory,
            CancellationToken cancellationToken = default) =>
            Task.FromResult("downloaded");
    }
}
