using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Downloads;

/// <summary>Persistence boundary for durable gallery queue state and content hashes.</summary>
public interface IGalleryDownloadQueuePersistence
{
    Task<OperationResult> PersistItemAsync(
        GalleryDownloadQueueItem item,
        CancellationToken cancellationToken = default);

    Task<OperationResult> PersistHashAsync(
        string hash,
        string path,
        CancellationToken cancellationToken = default);
}
