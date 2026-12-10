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
