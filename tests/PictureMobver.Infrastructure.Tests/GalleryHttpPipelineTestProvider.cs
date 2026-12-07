using System.Net;
using System.Net.Http.Headers;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class GalleryHttpPipelineTestProvider(HttpClient client)
    : BooruGalleryProviderBase("test", "Test", "https://example.test", client)
{
    public override Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GallerySearchPage([], request.Page, false));

    public override Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
}
