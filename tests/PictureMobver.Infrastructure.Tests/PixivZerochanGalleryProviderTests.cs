using PictureMobver.Infrastructure.Sources;
using System.Net;
using System.Text;
using Xunit;

namespace PictureMobver.Infrastructure.Tests;

public sealed class PixivZerochanGalleryProviderTests
{
    [Fact]
    public async Task Pixiv_SearchAsync_MapsArtworkAndUsesSafeSearchByDefault()
    {
        string? requestUrl = null;
        using var client = new HttpClient(new StubHandler(request =>
        {
            requestUrl = request.RequestUri!.ToString();
            return JsonResponse("""
                {"error":false,"body":{"illustManga":{"data":[
                  {"id":"123","title":"Artwork","userName":"Artist","url":"https://i.pximg.net/c/250x250_80_a2/img-master/img/2025/01/01/00/00/00/123_p0_master1200.jpg","width":1200,"height":1600,"tags":{"tags":[{"tag":"original"}]}}
                ],"total":1,"lastPage":1}}}
                """);
        }));
        using var provider = new PixivGalleryProvider(client);

        var result = await provider.SearchAsync(new("original"));

        Assert.Single(result.Posts);
        Assert.Equal(123, result.Posts[0].Id);
        Assert.Equal("original", result.Posts[0].Tags[0]);
        Assert.Contains("mode=safe", requestUrl);
        Assert.Contains("s_mode=s_tag_full", requestUrl);
        Assert.Contains("img-original", result.Posts[0].FileUrl);
    }

    [Fact]
    public async Task Pixiv_ViewerLoadsAllOriginalPagesAndSendsReferer()
    {
        var requests = new List<HttpRequestMessage>();
        using var client = new HttpClient(new StubHandler(request =>
        {
            requests.Add(CloneRequest(request));
            if (request.RequestUri!.AbsolutePath.EndsWith("/pages", StringComparison.Ordinal))
                return JsonResponse("""
                    {"error":false,"body":[
                      {"urls":{"original":"https://i.pximg.net/img-original/123_p0.jpg"}},
                      {"urls":{"original":"https://i.pximg.net/img-original/123_p1.jpg"}}
                    ]}
                    """);
            return ImageResponse();
        }));
        using var provider = new PixivGalleryProvider(client);
        var post = new PictureMobver.Core.Models.GalleryPost(
            "pixiv", 123, "https://i.pximg.net/preview.jpg",
            "https://i.pximg.net/img-original/123_p0.jpg", [], null, null, null, null, ".jpg");

        Assert.Equal(2, await provider.GetViewerMediaCountAsync(post));
        await using var image = await provider.OpenViewerReadAsync(post, 1);

        Assert.Equal(2, requests.Count);
        Assert.All(requests, request => Assert.Equal(new Uri("https://www.pixiv.net/"), request.Headers.Referrer));
        Assert.Equal("https://i.pximg.net/img-original/123_p1.jpg", requests[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task Pixiv_RejectsUntrustedMediaHosts()
    {
        using var client = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("Unexpected request.")));
        using var provider = new PixivGalleryProvider(client);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.OpenReadAsync(new Uri("https://attacker.example/image.jpg")));
    }

    [Fact]
    public async Task Zerochan_SearchAsyncMapsOriginalAndMetadata()
    {
        string? requestUrl = null;
        string? requestUserAgent = null;
        using var client = new HttpClient(new StubHandler(request =>
        {
            requestUrl = request.RequestUri!.ToString();
            requestUserAgent = string.Join(" ", request.Headers.UserAgent);
            return JsonResponse("""
                {"items":[
                  {"id":42,"url":"https://static.zerochan.net/Character.600.123456.jpg","full":"https://static.zerochan.net/Character.full.123456.jpg","width":1920,"height":1080,"size":12345,"tags":[{"name":"Character"},{"name":"Series"}]}
                ],"total":1,"page":1,"limit":50}
                """);
        }));
        using var provider = new ZerochanGalleryProvider(client, "TestUser");

        var result = await provider.SearchAsync(new("Character Series", PageSize: 50));

        Assert.Single(result.Posts);
        Assert.Equal(42, result.Posts[0].Id);
        Assert.Equal("https://static.zerochan.net/Character.full.123456.jpg", result.Posts[0].FileUrl);
        Assert.Equal(2, result.Posts[0].Tags.Count);
        Assert.Contains("Character,Series?json", requestUrl);
        Assert.Contains("PictureMobver", requestUserAgent);
    }

    [Fact]
    public async Task Zerochan_OpenDownloadAsyncSupportsRangeAndRejectsUntrustedHost()
    {
        HttpRequestMessage? captured = null;
        using var client = new HttpClient(new StubHandler(request =>
        {
            captured = CloneRequest(request);
            return ImageResponse();
        }));
        using var provider = new ZerochanGalleryProvider(client);
        var uri = new Uri("https://static.zerochan.net/image.jpg");

        await using var response = await provider.OpenDownloadAsync(uri, 128, "\"etag\"", null);

        Assert.Equal(128, captured!.Headers.Range!.Ranges.Single().From);
        Assert.Equal("https://www.zerochan.net/", captured.Headers.Referrer!.ToString());
        Assert.Contains("PictureMobver", string.Join(" ", captured.Headers.UserAgent));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.OpenReadAsync(new Uri("https://attacker.example/image.jpg")));
    }

    [Fact]
    public async Task Pixiv_SessionCookieIsSentOnlyToApiRequests()
    {
        var requests = new List<HttpRequestMessage>();
        using var client = new HttpClient(new StubHandler(request =>
        {
            requests.Add(CloneRequest(request));
            if (request.RequestUri!.Host.Equals("www.pixiv.net", StringComparison.OrdinalIgnoreCase))
                return JsonResponse("""{"error":false,"body":{"illustManga":{"data":[],"total":0,"lastPage":1}}}""");
            return ImageResponse();
        }));
        using var provider = new PixivGalleryProvider(client, "123456_session-token");

        await provider.SearchAsync(new("test"));
        await using var image = await provider.OpenReadAsync(new Uri("https://i.pximg.net/img-original/test.jpg"));

        Assert.True(provider.HasSession);
        Assert.Contains("PHPSESSID=123456_session-token", string.Join(";", requests[0].Headers.GetValues("Cookie")));
        Assert.False(requests[1].Headers.Contains("Cookie"));
        provider.SetSessionId(null);
        Assert.False(provider.HasSession);
        Assert.Throws<ArgumentException>(() => provider.SetSessionId("bad; injected"));
    }

    [Fact]
    public async Task Zerochan_SetUserNameUpdatesRequestUserAgent()
    {
        HttpRequestMessage? captured = null;
        using var client = new HttpClient(new StubHandler(request =>
        {
            captured = CloneRequest(request);
            return JsonResponse("""{"items":[],"total":0,"page":1,"limit":20}""");
        }));
        using var provider = new ZerochanGalleryProvider(client, "OldUser");
        provider.SetUserName("NewUser");

        await provider.SearchAsync(new("tag"));

        Assert.Contains("NewUser", string.Join(" ", captured!.Headers.UserAgent));
        Assert.DoesNotContain("OldUser", string.Join(" ", captured.Headers.UserAgent));
        Assert.Throws<ArgumentException>(() => provider.SetUserName("bad\r\nInjected"));
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage ImageResponse() =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3])
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") }
            }
        };

    private static HttpRequestMessage CloneRequest(HttpRequestMessage request)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);
        foreach (var header in request.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        return clone;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
