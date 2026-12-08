using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Uniform access to the explicit viewer-media contract.</summary>
public static class GallerySourceProviderViewerExtensions
{
    public static Task<int?> GetViewerMediaCountOrSingleAsync(
        this IGallerySourceProvider provider, GalleryPost post, CancellationToken cancellationToken = default) =>
        GetViewerProvider(provider).GetViewerMediaCountAsync(post, cancellationToken);

    public static Task<Stream> OpenViewerMediaAsync(
        this IGallerySourceProvider provider, GalleryPost post, int mediaIndex,
        CancellationToken cancellationToken = default) =>
        GetViewerProvider(provider).OpenViewerReadAsync(post, mediaIndex, cancellationToken);

    public static Task<Stream> OpenViewerReadAsync(
        this IGallerySourceProvider provider, GalleryPost post,
        CancellationToken cancellationToken = default) =>
        provider.OpenViewerMediaAsync(post, 0, cancellationToken);

    private static IViewerMediaProvider GetViewerProvider(IGallerySourceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider as IViewerMediaProvider
            ?? throw new InvalidOperationException(
                $"Gallery provider '{provider.SourceId}' must explicitly implement {nameof(IViewerMediaProvider)}.");
    }
}
