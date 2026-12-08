using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>
/// Optional capability for sources whose "post" is a container with several viewable images
/// (an E-Hentai gallery, a Pixiv multi-page work). Sources that do not implement it expose exactly
/// one viewer image per post. Callers should use <see cref="GallerySourceProviderViewerExtensions"/>
/// rather than probing the interface themselves.
/// </summary>
public interface IViewerMediaProvider : IGallerySourceProvider
{
    /// <summary>Number of viewer images in the post, or null when the source cannot tell yet.</summary>
    Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default);

    /// <summary>Opens the viewer image at the zero-based <paramref name="mediaIndex"/>.</summary>
    Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default);
}
