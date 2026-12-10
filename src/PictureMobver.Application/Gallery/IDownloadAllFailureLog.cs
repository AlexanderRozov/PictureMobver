using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>Infrastructure port for appending a failed or reduced-quality Download All outcome.</summary>
public interface IDownloadAllFailureLog
{
    Task AppendAsync(
        string destination,
        int page,
        GalleryPost post,
        string? error,
        CancellationToken cancellationToken = default);
}
