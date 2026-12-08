using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>Computes deterministic hashes for downloaded files and archive directories.</summary>
public interface IGalleryFileHashService
{
    Task<Result<string>> ComputeSha256Async(
        string path,
        CancellationToken cancellationToken = default);
}
