using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Convenience methods over the viewer contract inherited by every gallery source.</summary>
public static class GallerySourceProviderViewerExtensions
{
    public static Task<int?> GetViewerMediaCountOrSingleAsync(
        this IGallerySourceProvider provider, GalleryPost post, CancellationToken cancellationToken = default) =>
        provider.GetViewerMediaCountAsync(post, cancellationToken);

    public static Task<Stream> OpenViewerMediaAsync(
        this IGallerySourceProvider provider, GalleryPost post, int mediaIndex,
        CancellationToken cancellationToken = default) =>
        provider.OpenViewerReadAsync(post, mediaIndex, cancellationToken);

    public static Task<Stream> OpenViewerReadAsync(
        this IGallerySourceProvider provider, GalleryPost post,
        CancellationToken cancellationToken = default) =>
        provider.OpenViewerReadAsync(post, 0, cancellationToken);
}
