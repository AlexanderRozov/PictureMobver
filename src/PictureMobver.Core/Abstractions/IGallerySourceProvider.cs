using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>
/// Unified provider contract. Optional transfer operations are exposed here and advertised
/// through <see cref="Capabilities"/>; callers must not discover them using runtime type checks.
/// </summary>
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

    /// <summary>Downloads the provider's normal representation of a post.</summary>
    Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default);

    /// <summary>Returns the stable destination file name used by the resumable transfer pipeline.</summary>
    string GetDownloadFileName(GalleryPost post) =>
        throw new NotSupportedException($"Provider '{SourceId}' does not support resumable downloads.");

    /// <summary>Opens a media response, optionally starting at an offset for a resumable transfer.</summary>
    Task<GalleryMediaResponse> OpenDownloadAsync(
        Uri mediaUri,
        long offset,
        string? entityTag,
        DateTimeOffset? lastModified,
        CancellationToken cancellationToken = default) =>
        Task.FromException<GalleryMediaResponse>(
            new NotSupportedException($"Provider '{SourceId}' does not support resumable downloads."));

    /// <summary>Runs the shared resumable transfer for a post.</summary>
    Task<string> DownloadResumableAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        Task.FromException<string>(
            new NotSupportedException($"Provider '{SourceId}' does not support resumable downloads."));

    /// <summary>Downloads one representative image instead of the whole gallery container.</summary>
    Task<string> DownloadSingleImageAsync(
        GalleryPost post,
        string destinationDirectory,
        CancellationToken cancellationToken = default) =>
        Task.FromException<string>(
            new NotSupportedException($"Provider '{SourceId}' does not support single-image downloads."));

    /// <summary>Checks provider-specific archive completeness, such as an archive manifest.</summary>
    bool IsArchiveDownloadComplete(GalleryPost post, string destinationDirectory) => false;
}
