using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>
/// Optional media-transfer capability. Site providers keep authentication, CDN routing,
/// headers and URL fallback rules; the shared transfer engine owns files, checkpoints,
/// Range validation and atomic finalization.
/// </summary>
public interface IResumableGalleryDownloadProvider : IGallerySourceProvider
{
    bool SupportsResumableTransfer { get; }
    string GetDownloadFileName(GalleryPost post);

    Task<GalleryMediaResponse> OpenDownloadAsync(
        Uri mediaUri,
        long offset,
        string? entityTag,
        DateTimeOffset? lastModified,
        CancellationToken cancellationToken = default);

    Task<string> DownloadResumableAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default);
}
