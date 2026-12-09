using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GallerySearchServiceFailureTests
{
    [Fact]
    public async Task SearchAsync_ContinuesWithOtherProvidersAndKeepsCompletedPages()
    {
        var partial = new FailureIsolationProvider("partial", "Partial source", failAtPage: 2);
        var healthy = new FailureIsolationProvider("healthy", "Healthy source");
        var service = new GallerySearchService(
            new SearchGalleryPageUseCase(new GallerySourceProviderRegistry([partial, healthy])));

        var outcome = await service.SearchAsync(
            [partial, healthy],
            GallerySearchCriteria.Empty,
            new GallerySearchOptions(Page: 1, PageSize: 20, SafetyPageLimit: 5, PageConcurrency: 1));

        Assert.Equal(2, outcome.Sources.Count);
        Assert.Single(outcome.Sources[0].Posts);
        Assert.Contains(outcome.Sources[0].IncompleteReasons,
            reason => reason.Contains("page 2 failed", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(outcome.Sources[1].Posts);
        Assert.Empty(outcome.Sources[1].IncompleteReasons);
        Assert.Equal(1, healthy.Calls);
    }

    [Fact]
    public async Task SearchAsync_NavigateOnly_ReportsOneProviderFailureAndContinues()
    {
        var broken = new FailureIsolationProvider("broken", "Broken source", failAtPage: 1);
        var healthy = new FailureIsolationProvider("healthy", "Healthy source");
        var service = new GallerySearchService(
            new SearchGalleryPageUseCase(new GallerySourceProviderRegistry([broken, healthy])));

        var outcome = await service.SearchAsync(
            [broken, healthy],
            GallerySearchCriteria.Empty,
            new GallerySearchOptions(Page: 3, PageSize: 20) { NavigateOnly = true });

        Assert.Equal(2, outcome.Sources.Count);
        Assert.Single(outcome.Sources[0].IncompleteReasons);
        Assert.Empty(outcome.Sources[1].IncompleteReasons);
        Assert.Equal(1, healthy.Calls);
    }

    private sealed class FailureIsolationProvider(
        string sourceId,
        string displayName,
        int? failAtPage = null) : IGallerySourceProvider
    {
        public string SourceId { get; } = sourceId;
        public string DisplayName { get; } = displayName;
        public int Calls { get; private set; }

        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            if (request.Page == failAtPage)
                throw new InvalidOperationException("Simulated provider failure.");

            IReadOnlyList<GalleryPost> posts = request.Page == 1 && failAtPage == 2
                ? [new GalleryPost(
                    SourceId, 101, "https://example.test/preview.jpg",
                    "https://example.test/image.jpg", [], 640, 480, 1024, "safe", ".jpg")]
                : [];

            return Task.FromResult(new GallerySearchPage(
                posts,
                request.Page,
                HasMore: failAtPage == 2 && request.Page == 1));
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
            CancellationToken cancellationToken = default)
        {
            if (mediaIndex != 0)
                throw new ArgumentOutOfRangeException(nameof(mediaIndex));
            return OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
        }

        public Task<string> DownloadAsync(
            GalleryPost post,
            string destinationDirectory,
            CancellationToken cancellationToken = default) =>
            Task.FromResult("downloaded");
    }
}
