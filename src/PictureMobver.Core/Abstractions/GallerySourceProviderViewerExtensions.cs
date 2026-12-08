using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Uniform access to viewer media for providers with and without <see cref="IViewerMediaProvider"/>.</summary>
public static class GallerySourceProviderViewerExtensions
{
    public static Task<int?> GetViewerMediaCountOrSingleAsync(
        this IGallerySourceProvider provider, GalleryPost post, CancellationToken cancellationToken = default) =>
        provider is IViewerMediaProvider multi
            ? multi.GetViewerMediaCountAsync(post, cancellationToken)
            : Task.FromResult<int?>(1);

    public static Task<Stream> OpenViewerMediaAsync(
        this IGallerySourceProvider provider, GalleryPost post, int mediaIndex,
        CancellationToken cancellationToken = default)
    {
        if (provider is IViewerMediaProvider multi)
            return multi.OpenViewerReadAsync(post, mediaIndex, cancellationToken);
        return mediaIndex == 0
            ? provider.OpenViewerReadAsync(post, cancellationToken)
            : throw new ArgumentOutOfRangeException(nameof(mediaIndex),
                "This gallery source exposes one viewer image per post.");
    }
}
