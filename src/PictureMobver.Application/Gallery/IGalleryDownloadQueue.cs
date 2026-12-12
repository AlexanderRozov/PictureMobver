using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>
/// Application-facing queue workflow contract consumed by desktop presenters.
/// Infrastructure supplies the durable SQLite-backed implementation.
/// </summary>
public interface IGalleryDownloadQueue
{
    GalleryDownloadOrder QueueOrder { get; }
    IReadOnlyList<GalleryDownloadQueueItem> Items { get; }
    int PendingCount { get; }

    (int Pending, int Downloading, int Completed, int Failed, int Unavailable) GetStatusCounts(string sourceId);

    Task<OperationResult> LoadResultAsync(CancellationToken cancellationToken = default);
    Task<Result<int>> EnqueueResultAsync(IEnumerable<GalleryPost> posts, string destinationDirectory, CancellationToken cancellationToken = default);
    Task<OperationResult> SetOrderResultAsync(GalleryDownloadOrder order, CancellationToken cancellationToken = default);
    Task<Result<int>> RemoveResultAsync(IEnumerable<(string SourceId, long PostId)> keys, CancellationToken cancellationToken = default);
    Task<Result<int>> ClearResultAsync(CancellationToken cancellationToken = default);

    Task LoadAsync(CancellationToken cancellationToken = default);
    Task<int> EnqueueAsync(IEnumerable<GalleryPost> posts, string destinationDirectory, CancellationToken cancellationToken = default);
    Task SetOrderAsync(GalleryDownloadOrder order, CancellationToken cancellationToken = default);
    Task<int> RemoveAsync(IEnumerable<(string SourceId, long PostId)> keys, CancellationToken cancellationToken = default);
    Task<int> ClearAsync(CancellationToken cancellationToken = default);

    Task ProcessPendingAsync(IGallerySourceProvider provider, CancellationToken cancellationToken = default, IProgress<GalleryDownloadProgress>? progress = null);
    (int Current, int Maximum, int Active) GetConcurrencyStatus(string sourceId);
    ValueTask<IAsyncDisposable> AcquireProviderRequestAsync(string sourceId, CancellationToken cancellationToken = default);
    void ReportProviderRequestSuccess(string sourceId);
    void ReportProviderRequestFailure(string sourceId, bool rateLimited = false);
}
