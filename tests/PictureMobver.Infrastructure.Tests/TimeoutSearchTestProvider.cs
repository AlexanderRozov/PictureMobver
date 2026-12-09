using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class TimeoutSearchTestProvider : IGallerySourceProvider
{
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);
    public string SourceId => "timeout-test";
    public string DisplayName => "Timeout test";

    public async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("The delay should only finish by cancellation.");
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
