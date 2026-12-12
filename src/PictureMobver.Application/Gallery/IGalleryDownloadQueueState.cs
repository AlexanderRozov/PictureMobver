using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;

namespace PictureMobver.Application.Gallery;

/// <summary>State/persistence operations required by the Application queue processor.</summary>
public interface IGalleryDownloadQueueState
{
    IReadOnlyList<GalleryDownloadQueueItem> Items { get; }

    Task<GalleryDownloadQueueItem?> DequeueNextAsync(
        string sourceId,
        CancellationToken cancellationToken = default);

    Result<string?> FindExistingDownloadedPath(
        IGallerySourceProvider provider,
        GalleryDownloadQueueItem item);

    Task<OperationResult> UpdateAsync(
        GalleryDownloadQueueItem original,
        Func<GalleryDownloadQueueItem, GalleryDownloadQueueItem> update,
        CancellationToken cancellationToken = default);

    Task<string?> RegisterContentHashAsync(
        string hash,
        string path,
        CancellationToken cancellationToken = default);

    Task<OperationResult> PersistHashAsync(
        string hash,
        string path,
        CancellationToken cancellationToken = default);
}
