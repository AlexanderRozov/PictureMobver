using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery;

/// <summary>Persistence port for durable gallery queue state and content hashes.</summary>
public interface IGalleryDownloadQueuePersistence
{
    Task<Result<GalleryDownloadQueueSnapshot>> LoadSnapshotAsync(CancellationToken cancellationToken = default);
    Task<OperationResult> ImportLegacyItemsAsync(IReadOnlyList<GalleryDownloadQueueItem> items, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteHashesAsync(IReadOnlyList<string> hashes, CancellationToken cancellationToken = default);
    Task<OperationResult> PersistItemsAsync(IReadOnlyList<GalleryDownloadQueueItem> items, CancellationToken cancellationToken = default);
    Task<Result<int>> RemoveItemsAsync(IReadOnlyList<(string SourceId, long PostId)> keys, CancellationToken cancellationToken = default);
    Task<Result<int>> ClearItemsAsync(GalleryDownloadStatus preservedStatus, CancellationToken cancellationToken = default);
    Task<OperationResult> PersistQueueOrderAsync(GalleryDownloadOrder order, CancellationToken cancellationToken = default);
    Task<OperationResult> PersistItemAsync(GalleryDownloadQueueItem item, CancellationToken cancellationToken = default);
    Task<OperationResult> PersistHashAsync(string hash, string path, CancellationToken cancellationToken = default);
}
