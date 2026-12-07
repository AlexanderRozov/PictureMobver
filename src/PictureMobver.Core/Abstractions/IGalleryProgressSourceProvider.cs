using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Provides progress reporting capability for gallery operations.</summary>
public interface IGalleryProgressSourceProvider : IGallerySourceProvider
{
    Task<string> DownloadWithProgressAsync(GalleryPost post, string destinationDirectory, IProgress<GalleryDownloadProgress>? progress, CancellationToken cancellationToken);
}
