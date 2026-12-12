using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Results;
using PictureMobver.Infrastructure.Gallery;

namespace PictureMobver.Infrastructure.Tests;

public sealed class FailingGalleryDownloadQueuePersistence : IGalleryDownloadQueuePersistence
{
    private readonly bool _failMutations;

    public FailingGalleryDownloadQueuePersistence(bool failMutations = false) =>
        _failMutations = failMutations;

    private OperationResult MutationResult() => _failMutations
        ? OperationResult.Failure(Error.Storage("test.queue.mutation", "Simulated queue mutation failure."))
        : OperationResult.Success();
    public Task<Result<GalleryDownloadQueueSnapshot>> LoadSnapshotAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<GalleryDownloadQueueSnapshot>.Success(
            new GalleryDownloadQueueSnapshot(Array.Empty<GalleryDownloadQueueItem>(),
                GalleryDownloadOrder.OldestFirst, new Dictionary<string, string>())));

    public Task<OperationResult> ImportLegacyItemsAsync(IReadOnlyList<GalleryDownloadQueueItem> items, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Success());

    public Task<OperationResult> DeleteHashesAsync(IReadOnlyList<string> hashes, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Success());

    public Task<OperationResult> PersistItemsAsync(IReadOnlyList<GalleryDownloadQueueItem> items, CancellationToken cancellationToken = default) =>
        Task.FromResult(MutationResult());

    public Task<Result<int>> RemoveItemsAsync(IReadOnlyList<(string SourceId, long PostId)> keys, CancellationToken cancellationToken = default) =>
        Task.FromResult(_failMutations
            ? Result<int>.Failure(Error.Storage("test.queue.mutation", "Simulated queue mutation failure."))
            : Result<int>.Success(keys.Count));

    public Task<Result<int>> ClearItemsAsync(GalleryDownloadStatus preservedStatus, CancellationToken cancellationToken = default) =>
        Task.FromResult(_failMutations
            ? Result<int>.Failure(Error.Storage("test.queue.mutation", "Simulated queue mutation failure."))
            : Result<int>.Success(0));

    public Task<OperationResult> PersistQueueOrderAsync(GalleryDownloadOrder order, CancellationToken cancellationToken = default) =>
        Task.FromResult(MutationResult());

    public Task<OperationResult> PersistItemAsync(GalleryDownloadQueueItem item, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure(Error.Storage("test.queue.item_storage", "Simulated queue database write failure.")));

    public Task<OperationResult> PersistHashAsync(string hash, string path, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Failure(Error.Storage("test.queue.hash_storage", "Simulated queue hash write failure.")));
}
