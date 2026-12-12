using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Tests.Gallery;

internal sealed class GalleryThumbnailAcquisitionTestProvider : IGallerySourceProvider
{
    public byte[] Response { get; set; } = [1, 2, 3];
    public int ViewerOpenCount { get; private set; }
    public int UrlOpenCount { get; private set; }
    public string SourceId => "test";
    public string DisplayName => "Test";

    public static GalleryPost CreatePost() => new(
        "test", 42, "https://example.test/preview.jpg", "https://example.test/original.jpg",
        [], 640, 480, 123, null, ".jpg");

    public Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
        Task.FromResult<int?>(1);

    public Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
    {
        ViewerOpenCount++;
        return Task.FromResult<Stream>(new MemoryStream(Response, writable: false));
    }

    public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        UrlOpenCount++;
        return Task.FromResult<Stream>(new MemoryStream(Response, writable: false));
    }

    public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
