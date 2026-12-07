using PictureMobver.Application.Results;
using PictureMobver.Infrastructure.Downloads;

namespace PictureMobver.Infrastructure.Tests;

public sealed class FailingGalleryDownloadQueuePersistence : IGalleryDownloadQueuePersistence
{
    public Task<OperationResult> PersistItemAsync(
        GalleryDownloadQueueItem item,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure(
            Error.Storage("test.queue.item_storage", "Simulated queue database write failure.")));

    public Task<OperationResult> PersistHashAsync(
        string hash,
        string path,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure(
            Error.Storage("test.queue.hash_storage", "Simulated queue hash write failure.")));
}
