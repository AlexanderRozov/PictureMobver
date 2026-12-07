using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;
using System.Net;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

public sealed class KonachanSafebooruProviderTests
{
    [Fact]
    public async Task Konachan_MapsMoebooruPostAndUsesOneBasedPagination()
    {
        const string json = """
        [{
          "id": 1201,
          "file_url": "https://konachan.com/image/1201.png",
          "preview_url": "https://konachan.com/preview/1201.jpg",
          "sample_url": "https://konachan.com/sample/1201.jpg",
          "tags": "blue_hair smile",
          "width": 1920,
          "height": 1080,
          "file_size": 45678,
          "rating": "s",
          "file_ext": "png"
        }]
        """;
        string? requestedUrl = null;
        using var client = new HttpClient(new StubHandler(request =>
        {
            requestedUrl = request.RequestUri!.AbsoluteUri;
            return JsonResponse(json);
        }));
        using var provider = new KonachanGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("blue_hair", Page: 3, PageSize: 25));

        var post = Assert.Single(page.Posts);
        Assert.Equal("konachan", post.SourceId);
        Assert.Equal(1201, post.Id);
        Assert.Equal(new[] { "blue_hair", "smile" }, post.Tags);
        Assert.Equal(1920, post.Width);
        Assert.Equal(1080, post.Height);
        Assert.Equal(45678, post.FileSize);
        Assert.Equal(".png", post.FileExtension);
        Assert.Equal("https://konachan.com/preview/1201.jpg", post.PreviewUrl);
        Assert.Contains("post.json?limit=25&page=3&tags=blue_hair", requestedUrl);
        Assert.True(page.HasMore);
    }

    [Fact]
    public async Task Konachan_UsesTagAutocompleteEndpoint()
    {
        using var client = new HttpClient(new StubHandler(_ => JsonResponse(
            """[{"name":"blue_hair"},{"name":"blue_eyes"},{"name":"blue_hair"}]""")));
        using var provider = new KonachanGalleryProvider(client);

        var tags = await provider.SuggestTagsAsync("blue");

        Assert.Equal(new[] { "blue_hair", "blue_eyes" }, tags);
    }

    [Fact]
    public async Task Konachan_RejectsMediaOnUntrustedHost()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3])
        }));
        using var provider = new KonachanGalleryProvider(client);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.OpenReadAsync(new Uri("https://attacker.example/image.jpg")));
    }

    [Fact]
    public async Task Safebooru_MapsDapiPostAndConvertsPageToZeroBasedPid()
    {
        const string json = """
        {"post":[
          {
            "id": 991,
            "file_url": "https://img.safebooru.org/images/1/991.jpg",
            "preview_url": "https://img.safebooru.org/thumbnails/1/thumbnail_991.jpg",
            "sample_url": "https://img.safebooru.org/samples/991.jpg",
            "tags": "cat blue_eyes",
            "width": 800,
            "height": 600,
            "file_size": 123456,
            "rating": "safe",
            "image": "991.jpg"
          }
        ]}
        """;
        string? requestedUrl = null;
        using var client = new HttpClient(new StubHandler(request =>
        {
            requestedUrl = request.RequestUri!.AbsoluteUri;
            return JsonResponse(json);
        }));
        using var provider = new SafebooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("cat", Page: 4, PageSize: 80));

        var post = Assert.Single(page.Posts);
        Assert.Equal("safebooru", post.SourceId);
        Assert.Equal(991, post.Id);
        Assert.Equal(new[] { "cat", "blue_eyes" }, post.Tags);
        Assert.Equal(800, post.Width);
        Assert.Equal(600, post.Height);
        Assert.Equal("https://img.safebooru.org/thumbnails/1/thumbnail_991.jpg", post.PreviewUrl);
        Assert.Equal("https://img.safebooru.org/samples/991.jpg", post.SampleUrl);
        Assert.Contains("pid=3", requestedUrl);
        Assert.Contains("limit=80", requestedUrl);
        Assert.True(page.HasMore);
    }

    [Fact]
    public async Task Safebooru_UsesDapiTagAutocomplete()
    {
        using var client = new HttpClient(new StubHandler(_ => JsonResponse(
            """[{"name":"cat"},{"name":"cat_ears"}]""")));
        using var provider = new SafebooruGalleryProvider(client);

        var tags = await provider.SuggestTagsAsync("cat");

        Assert.Equal(new[] { "cat", "cat_ears" }, tags);
    }

    [Fact]
    public async Task Safebooru_RejectsMediaOnUntrustedHostAndSupportsRangeOnTrustedHost()
    {
        HttpRequestMessage? captured = null;
        using var client = new HttpClient(new StubHandler(request =>
        {
            captured = request;
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([4, 5, 6])
            };
            response.Content.Headers.ContentRange =
                new System.Net.Http.Headers.ContentRangeHeaderValue(10, 12, 100);
            return response;
        }));
        using var provider = new SafebooruGalleryProvider(client);

        var response = await provider.OpenDownloadAsync(
            new Uri("https://img.safebooru.org/images/1/image.jpg"), 10, null, null);
        await response.DisposeAsync();

        Assert.Equal(10, captured!.Headers.Range!.Ranges.Single().From);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.OpenReadAsync(new Uri("https://attacker.example/image.jpg")));
    }

    [Fact]
    public async Task Safebooru_TreatsAnEmptyDapiBodyAsAnEmptyPage()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(string.Empty, Encoding.UTF8, "application/json")
        }));
        using var provider = new SafebooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("no_such_tag"));

        Assert.Empty(page.Posts);
        Assert.False(page.HasMore);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
