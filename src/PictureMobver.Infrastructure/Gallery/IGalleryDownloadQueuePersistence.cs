using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>Persistence boundary for durable gallery queue state and content hashes.</summary>
public interface IGalleryDownloadQueuePersistence
{
    Task<Result<GalleryDownloadQueueSnapshot>> LoadSnapshotAsync(CancellationToken cancellationToken = default);
    Task<OperationResult> ImportLegacyItemsAsync(IReadOnlyList<GalleryDownloadQueueItem> items, CancellationToken cancellationToken = default);
    Task<OperationResult> DeleteHashesAsync(IReadOnlyList<string> hashes, CancellationToken cancellationToken = default);
    Task<OperationResult> PersistItemAsync(GalleryDownloadQueueItem item, CancellationToken cancellationToken = default);
    Task<OperationResult> PersistHashAsync(string hash, string path, CancellationToken cancellationToken = default);
}
