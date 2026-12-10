using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GallerySearchProviderIsolationTests
{
    [Fact]
    public async Task SearchAsync_FastProviderProducesPostsWhileEarlierProviderIsStillWaiting()
    {
        var slowProvider = new BlockingGallerySearchProvider("slow", "Slow source");
        var fastProvider = new ImmediateGallerySearchProvider("fast", "Fast source");
        var service = new GallerySearchService(
            new SearchGalleryPageUseCase(
                new GallerySourceProviderRegistry([slowProvider, fastProvider]),
                requestTimeout: TimeSpan.FromSeconds(3)));

        var fastPostDiscovered = new TaskCompletionSource<GalleryPost>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var searchTask = service.SearchAsync(
            [slowProvider, fastProvider],
            GallerySearchCriteria.Empty,
            new GallerySearchOptions(PageSize: 1, SafetyPageLimit: 1, PageConcurrency: 1),
            new GallerySearchCallbacks
            {
                OnPostDiscovered = (post, _, _) =>
                {
                    if (post.SourceId == fastProvider.SourceId)
                        fastPostDiscovered.TrySetResult(post);
                    return ValueTask.CompletedTask;
                }
            });

        var discovered = await fastPostDiscovered.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(fastProvider.SourceId, discovered.SourceId);
        Assert.False(searchTask.IsCompleted);

        slowProvider.Release();
        var outcome = await searchTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(2, outcome.Sources.Count);
        Assert.Empty(outcome.Sources[0].Posts);
        Assert.Single(outcome.Sources[1].Posts);
        Assert.Equal(fastProvider.SourceId, outcome.Sources[1].Posts[0].SourceId);
    }
}

internal sealed class BlockingGallerySearchProvider(string sourceId, string displayName)
    : IGallerySourceProvider
{
    private readonly TaskCompletionSource _release = new(
        TaskCreationOptions.RunContinuationsAsynchronously);

    public string SourceId { get; } = sourceId;
    public string DisplayName { get; } = displayName;

    public void Release() => _release.TrySetResult();

    public async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request,
        CancellationToken cancellationToken = default)
    {
        await _release.Task.WaitAsync(cancellationToken);
        return new GallerySearchPage([], request.Page, HasMore: false);
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<Stream> OpenReadAsync(
        Uri mediaUri, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream>(Stream.Null);

    public Task<int?> GetViewerMediaCountAsync(
        GalleryPost post, CancellationToken cancellationToken = default) =>
        Task.FromResult<int?>(1);

    public Task<Stream> OpenViewerReadAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default) =>
        OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);

    public Task<string> DownloadAsync(
        GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.Empty);
}

internal sealed class ImmediateGallerySearchProvider(string sourceId, string displayName)
    : IGallerySourceProvider
{
    public string SourceId { get; } = sourceId;
    public string DisplayName { get; } = displayName;

    public Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var post = new GalleryPost(
            SourceId,
            1,
            "https://example.test/preview/1.jpg",
            "https://example.test/original/1.jpg",
            [],
            100,
            100,
            1024,
            "s",
            ".jpg");
        return Task.FromResult(new GallerySearchPage([post], request.Page, HasMore: false));
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<Stream> OpenReadAsync(
        Uri mediaUri, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream>(Stream.Null);

    public Task<int?> GetViewerMediaCountAsync(
        GalleryPost post, CancellationToken cancellationToken = default) =>
        Task.FromResult<int?>(1);

    public Task<Stream> OpenViewerReadAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default) =>
        OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);

    public Task<string> DownloadAsync(
        GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.Empty);
}
