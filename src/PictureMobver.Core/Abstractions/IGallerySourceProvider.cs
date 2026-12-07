using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Searches a remote gallery and resolves preview/original media streams.</summary>
public interface IGallerySourceProvider
{
    string SourceId { get; }
    string DisplayName { get; }
    ProviderCapabilities Capabilities => ProviderCapabilities.Legacy;
    Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default);
    Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default);
    Task<Stream> OpenViewerReadAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
        OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
    Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
        Task.FromResult<int?>(1);
    Task<Stream> OpenViewerReadAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default) =>
        mediaIndex == 0
            ? OpenViewerReadAsync(post, cancellationToken)
            : throw new ArgumentOutOfRangeException(nameof(mediaIndex), "This gallery source exposes one viewer image per post.");
    /// <summary>Returns alternate original URLs to try after the indexed URL fails with 404.</summary>
    Task<IReadOnlyList<Uri>> ResolveOriginalMediaUrlsAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Uri>>(Array.Empty<Uri>());
    Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default);
}
