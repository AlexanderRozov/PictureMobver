using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>
/// Explicit viewer-media capability implemented by every gallery source. Single-image sources
/// return a count of one and accept only index zero; container sources expose their actual
/// indexed media count and resolve each index according to their own source semantics.
/// </summary>
public interface IViewerMediaProvider : IGallerySourceProvider
{
    /// <summary>Number of viewer images in the post, or null when the source cannot tell yet.</summary>
    Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default);

    /// <summary>Opens the viewer image at the zero-based <paramref name="mediaIndex"/>.</summary>
    Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default);
}
