using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal class FakeProvider : IGallerySourceProvider
{
    public int Calls { get; protected set; }
    public string SourceId => "fake";
    public string DisplayName => "Fake";

    public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public virtual Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        Task.FromResult("downloaded");
}