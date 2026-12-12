using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Tests.Gallery;

internal sealed class GalleryThumbnailAcquisitionTestQueue : IGalleryDownloadQueue
{
    public int AcquireCount { get; private set; }
    public int SuccessCount { get; private set; }
    public int FailureCount { get; private set; }
    public GalleryDownloadOrder QueueOrder => default;
    public IReadOnlyList<GalleryDownloadQueueItem> Items => [];
    public int PendingCount => 0;

    public (int Pending, int Downloading, int Completed, int Failed, int Unavailable) GetStatusCounts(string sourceId) => default;
    public Task<OperationResult> LoadResultAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<Result<int>> EnqueueResultAsync(IEnumerable<GalleryPost> posts, string destinationDirectory, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<OperationResult> SetOrderResultAsync(GalleryDownloadOrder order, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<Result<int>> RemoveResultAsync(IEnumerable<(string SourceId, long PostId)> keys, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<Result<int>> ClearResultAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task LoadAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<int> EnqueueAsync(IEnumerable<GalleryPost> posts, string destinationDirectory, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task SetOrderAsync(GalleryDownloadOrder order, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<int> RemoveAsync(IEnumerable<(string SourceId, long PostId)> keys, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<int> ClearAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task ProcessPendingAsync(IGallerySourceProvider provider, CancellationToken cancellationToken = default, IProgress<GalleryDownloadProgress>? progress = null) => throw new NotSupportedException();
    public (int Current, int Maximum, int Active) GetConcurrencyStatus(string sourceId) => default;

    public ValueTask<IAsyncDisposable> AcquireProviderRequestAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        AcquireCount++;
        return ValueTask.FromResult<IAsyncDisposable>(new GalleryThumbnailAcquisitionTestPermit());
    }

    public void ReportProviderRequestSuccess(string sourceId) => SuccessCount++;
    public void ReportProviderRequestFailure(string sourceId, bool rateLimited = false) => FailureCount++;
}
