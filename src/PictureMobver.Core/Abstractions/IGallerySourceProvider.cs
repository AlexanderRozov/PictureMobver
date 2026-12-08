using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Searches a remote gallery and resolves preview/original media streams.</summary>
public interface IGallerySourceProvider : IViewerMediaProvider
{
    string SourceId { get; }
    string DisplayName { get; }
    ProviderCapabilities Capabilities => ProviderCapabilities.Legacy;
    Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default);
    Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default);
    // Viewer access is an explicit IViewerMediaProvider capability. Every concrete gallery
    // provider must declare how it exposes a post to the viewer.
    /// <summary>Returns alternate original URLs to try after the indexed URL fails with 404.</summary>
    Task<IReadOnlyList<Uri>> ResolveOriginalMediaUrlsAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Uri>>(Array.Empty<Uri>());
    Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default);
}
