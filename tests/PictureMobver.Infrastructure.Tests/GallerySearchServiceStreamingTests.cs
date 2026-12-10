using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GallerySearchServiceStreamingTests
{
    [Fact]
    public async Task SearchAsync_ReportsCompletedPagesBeforeTheSlowestPageInTheBatch()
    {
        var provider = new OutOfOrderGallerySearchProvider();
        var searchPage = new SearchGalleryPageUseCase(
            new GallerySourceProviderRegistry([provider]),
            requestTimeout: TimeSpan.FromSeconds(3));
        var service = new GallerySearchService(searchPage);
        var secondPageCompleted = new TaskCompletionSource<GallerySearchPageProgress>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var searchTask = service.SearchAsync(
            [provider],
            GallerySearchCriteria.Empty,
            new GallerySearchOptions(PageSize: 1, SafetyPageLimit: 4, PageConcurrency: 4),
            new GallerySearchCallbacks
            {
                OnPageCompleted = progress =>
                {
                    if (progress.Page == 2)
                        secondPageCompleted.TrySetResult(progress);
                }
            });

        var pageProgress = await secondPageCompleted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, pageProgress.Page);
        Assert.Equal(4, pageProgress.PagesInBatch);
        Assert.Equal(1, pageProgress.ReturnedPostCount);
        Assert.Equal(4, pageProgress.TotalPages);
        Assert.Equal(4, pageProgress.TotalCount);

        provider.ReleasePageOne();
        var outcome = await searchTask.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(4, outcome.Sources.Single().PostCount);
        Assert.Equal(new long[] { 1, 2, 3, 4 }, outcome.Sources.Single().Posts.Select(post => post.Id));
    }
}

internal sealed class OutOfOrderGallerySearchProvider : IGallerySourceProvider
{
    private readonly TaskCompletionSource _releaseFirstPage =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string SourceId => "stream-test";
    public string DisplayName => "Streaming test";

    public void ReleasePageOne() => _releaseFirstPage.TrySetResult();

    public async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Page == 1)
            await _releaseFirstPage.Task.WaitAsync(cancellationToken);
        else
            await Task.Delay(TimeSpan.FromMilliseconds(10 * request.Page), cancellationToken);

        var post = new GalleryPost(
            SourceId,
            request.Page,
            $"https://example.test/preview/{request.Page}.jpg",
            $"https://example.test/original/{request.Page}.jpg",
            [],
            100,
            100,
            1024,
            "s",
            ".jpg");

        return new GallerySearchPage(
            [post],
            request.Page,
            request.Page < 4,
            TotalCount: 4,
            IsTotalCountExact: true,
            TotalPages: 4);
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream>(Stream.Null);

    public Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
        Task.FromResult<int?>(1);

    public Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default) =>
        OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);

    public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.Empty);
}
