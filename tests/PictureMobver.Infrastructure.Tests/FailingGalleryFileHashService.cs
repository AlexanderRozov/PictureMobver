using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Infrastructure.Gallery;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class FailingGalleryFileHashService : IGalleryFileHashService
{
    public Task<Result<string>> ComputeSha256Async(
        string path,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<string>.Failure(
            Error.Storage("test.file_hash.storage", "Simulated local file read failure.")));
}
