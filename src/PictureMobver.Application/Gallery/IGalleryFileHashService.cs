using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery;

/// <summary>Port for deterministic hashes of downloaded files and archive directories.</summary>
public interface IGalleryFileHashService
{
    Task<Result<string>> ComputeSha256Async(string path, CancellationToken cancellationToken = default);
}
