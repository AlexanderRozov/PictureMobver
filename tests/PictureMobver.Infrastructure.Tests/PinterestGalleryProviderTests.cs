using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources.Pinterest;

namespace PictureMobver.Infrastructure.Tests;

public sealed class PinterestGalleryProviderTests
{
    [Fact]
    public async Task Board_pages_follow_bookmark_and_send_oauth_bearer_token()
    {
        var requests = new List<(string Uri, string? Authorization)>();
        using var client = new HttpClient(new StubHandler(request =>
        {
            requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString()));
            var json = request.RequestUri!.Query.Contains("bookmark=", StringComparison.Ordinal)
                ? """{"items":[],"bookmark":null}"""
                : """{"items":[{"id":"123","media":{"images":{"original":{"url":"https://i.pinimg.com/originals/a/b/c.jpg","width":1200,"height":1600},"150x150":{"url":"https://i.pinimg.com/150x150/a/b/c.jpg","width":150,"height":150}}}}],"bookmark":"opaque/bookmark=="}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new PinterestGalleryProvider(client, "12345678901234567890");

        var first = await provider.SearchAsync(new GallerySearchRequest("board_id:456", Page: 1, PageSize: 2));
        var second = await provider.SearchAsync(new GallerySearchRequest("board_id:456", Page: 2, PageSize: 2));

        Assert.True(first.HasMore);
        Assert.Equal("opaque/bookmark==", first.NextCursor);
        Assert.False(second.HasMore);
        Assert.Null(second.NextCursor);
        Assert.Equal(2, requests.Count);
        Assert.All(requests, request => Assert.Equal("Bearer 12345678901234567890", request.Authorization));
        Assert.Contains("boards/456/pins", requests[0].Uri);
        Assert.Contains("bookmark=opaque%2Fbookmark%3D%3D", requests[1].Uri);
    }

    [Fact]
    public async Task Viewer_reads_original_from_cdn_without_forwarding_api_token()
    {
        var requests = new List<(string Host, string? Authorization)>();
        byte[] imageBytes = [0xFF, 0xD8, 0xFF, 0xD9];
        using var client = new HttpClient(new StubHandler(request =>
        {
            requests.Add((request.RequestUri!.Host, request.Headers.Authorization?.ToString()));
            if (request.RequestUri.Host.Equals("api.pinterest.com", StringComparison.OrdinalIgnoreCase))
            {
                const string json = """{"items":[{"id":"123","media":{"media_type":"image","images":{"150x150":{"url":"https://i.pinimg.com/150x150/a/b/c.jpg","width":150,"height":150},"1200x":{"url":"https://i.pinimg.com/1200x/a/b/c.jpg","width":1200,"height":1600}}}}],"bookmark":null}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(imageBytes)
                {
                    Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") }
                }
            };
        }));
        using var provider = new PinterestGalleryProvider(client, "12345678901234567890");

        var page = await provider.SearchAsync(new GallerySearchRequest("board_id:456"));
        var post = Assert.Single(page.Posts);
        Assert.Equal(1, await provider.GetViewerMediaCountAsync(post));
        await using var stream = await provider.OpenViewerReadAsync(post, 0);
        using var output = new MemoryStream();
        await stream.CopyToAsync(output);

        Assert.Equal(imageBytes, output.ToArray());
        Assert.Equal("Bearer 12345678901234567890",
            requests.Single(request => request.Host == "api.pinterest.com").Authorization);
        Assert.Null(requests.Single(request => request.Host == "i.pinimg.com").Authorization);
    }

    [Fact]
    public async Task Text_search_without_board_id_is_explicitly_not_supported_yet()
    {
        using var client = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("No request expected.")));
        using var provider = new PinterestGalleryProvider(client, "12345678901234567890");

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            provider.SearchAsync(new GallerySearchRequest("landscape photography")));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responseFactory(request));
        }
    }
}
