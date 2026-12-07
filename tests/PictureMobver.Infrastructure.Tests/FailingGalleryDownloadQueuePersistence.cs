using PictureMobver.Application.Results;
using PictureMobver.Infrastructure.Gallery;

namespace PictureMobver.Infrastructure.Tests;

public sealed class FailingGalleryDownloadQueuePersistence : IGalleryDownloadQueuePersistence
{
    public Task<Result<GalleryDownloadQueueSnapshot>> LoadSnapshotAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<GalleryDownloadQueueSnapshot>.Success(
            new GalleryDownloadQueueSnapshot(Array.Empty<GalleryDownloadQueueItem>(),
                GalleryDownloadOrder.OldestFirst, new Dictionary<string, string>())));

    public Task<OperationResult> ImportLegacyItemsAsync(IReadOnlyList<GalleryDownloadQueueItem> items, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Success());

    public Task<OperationResult> DeleteHashesAsync(IReadOnlyList<string> hashes, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Success());

    public Task<OperationResult> PersistItemAsync(GalleryDownloadQueueItem item, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure(Error.Storage("test.queue.item_storage", "Simulated queue database write failure.")));

    public Task<OperationResult> PersistHashAsync(string hash, string path, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure(Error.Storage("test.queue.hash_storage", "Simulated queue hash write failure.")));
}
