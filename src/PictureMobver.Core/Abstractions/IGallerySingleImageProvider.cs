using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>
/// Optional capability for sources whose "post" is a container (an E-Hentai gallery): download just one
/// representative image (the first page) instead of the whole container.
/// </summary>
public interface IGallerySingleImageProvider
{
    Task<string> DownloadSingleImageAsync(
        GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default);
}
