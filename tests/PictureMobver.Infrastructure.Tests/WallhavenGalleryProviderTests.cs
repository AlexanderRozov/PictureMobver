using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;
using System.Net;
using System.Text;
using Xunit;

namespace PictureMobver.Infrastructure.Tests;

public sealed class WallhavenGalleryProviderTests
{
    [Fact]
    public async Task SearchAsync_MapsMetadataAndPagination()
    {
        const string json = """
        {
          "data": [{
            "id": "94x38z",
            "path": "https://w.wallhaven.cc/full/94/wallhaven-94x38z.jpg",
            "purity": "sfw",
            "dimension_x": 6742,
            "dimension_y": 3534,
            "file_size": 5070446,
            "file_type": "image/jpeg",
            "thumbs": {
              "small": "https://th.wallhaven.cc/small/94/94x38z.jpg",
              "large": "https://th.wallhaven.cc/lg/94/94x38z.jpg"
            },
            "tags": [{ "name": "anime" }, { "name": "blue_hair" }]
          }],
          "meta": { "current_page": 2, "last_page": 9, "per_page": 24, "total": 201 }
        }
        """;
        using var client = CreateClient(_ => JsonResponse(json));
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        var page = await provider.SearchAsync(new GallerySearchRequest("blue_hair", Page: 2, PageSize: 100));

        var post = Assert.Single(page.Posts);
        Assert.Equal("wallhaven", post.SourceId);
        Assert.True(post.Id > 0);
        Assert.Equal("https://w.wallhaven.cc/full/94/wallhaven-94x38z.jpg", post.FileUrl);
        Assert.Equal("https://th.wallhaven.cc/small/94/94x38z.jpg", post.PreviewUrl);
        Assert.Equal(new[] { "anime", "blue_hair" }, post.Tags);
        Assert.Equal(6742, post.Width);
        Assert.Equal(3534, post.Height);
        Assert.Equal(5070446L, post.FileSize);
        Assert.Equal(".jpg", post.FileExtension);
        Assert.Equal(2, page.Page);
        Assert.Equal(9, page.TotalPages);
        Assert.Equal(201L, page.TotalCount);
        Assert.True(page.HasMore);
        Assert.True(page.IsTotalCountExact);
    }

    [Fact]
    public async Task SearchAsync_UsesSafeDefaultsAndMapsSupportedFilters()
    {
        string? requestQuery = null;
        using var client = CreateClient(request =>
        {
            requestQuery = request.RequestUri!.Query;
            return JsonResponse("""{"data":[],"meta":{"current_page":1,"last_page":1,"per_page":24,"total":0}}""");
        });
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        await provider.SearchAsync(new GallerySearchRequest(
            "anime girl rating:safe category:anime sort:toplist topRange:1M atleast:3840x2160 ratio:16x9 color:#336699"));

        Assert.Contains("q=anime%20girl", requestQuery);
        Assert.Contains("categories=010", requestQuery);
        Assert.Contains("purity=100", requestQuery);
        Assert.Contains("sorting=toplist", requestQuery);
        Assert.Contains("toplist_range=1M", requestQuery);
        Assert.Contains("atleast=3840x2160", requestQuery);
        Assert.Contains("ratios=16x9", requestQuery);
        Assert.Contains("colors=336699", requestQuery);
    }

    [Fact]
    public async Task SearchAsync_ConsumesStructuredFiltersAndAdvertisesCapabilities()
    {
        string? requestQuery = null;
        using var client = CreateClient(request =>
        {
            requestQuery = request.RequestUri!.Query;
            return JsonResponse("""{"data":[],"meta":{"current_page":1,"last_page":1,"per_page":24,"total":0}}""");
        });
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        await provider.SearchAsync(new GallerySearchRequest(
            "landscape",
            Filters: new Dictionary<string, string>
            {
                ["category"] = "general",
                ["rating"] = "safe",
                ["atleast"] = "3840x2160",
                ["sort"] = "toplist",
                ["toprange"] = "1M"
            }));

        Assert.Contains("q=landscape", requestQuery);
        Assert.Contains("categories=100", requestQuery);
        Assert.Contains("purity=100", requestQuery);
        Assert.Contains("sorting=toplist", requestQuery);
        Assert.Contains("toplist_range=1M", requestQuery);
        Assert.Contains("atleast=3840x2160", requestQuery);
        Assert.True(provider.Capabilities.SupportsSearch);
        Assert.True(provider.Capabilities.SupportsPagination);
        Assert.True(provider.Capabilities.SupportsAuthentication);
        Assert.True(provider.Capabilities.SupportsResumableDownloads);
        Assert.Contains("category", provider.Capabilities.SupportedFilters);
        Assert.Contains("rating", provider.Capabilities.SupportedFilters);
    }

    [Fact]
    public async Task SearchAsync_SendsApiKeyInHeaderAndNeverInUrl()
    {
        const string key = "secret-api-key";
        string? actualHeader = null;
        string? actualUrl = null;
        using var client = CreateClient(request =>
        {
            actualHeader = request.Headers.GetValues("X-API-Key").Single();
            actualUrl = request.RequestUri!.ToString();
            return JsonResponse("""{"data":[],"meta":{"current_page":1,"last_page":1,"per_page":24,"total":0}}""");
        });
        using var provider = new WallhavenGalleryProvider(
            client, apiKey: key, minimumRequestInterval: TimeSpan.Zero);

        await provider.SearchAsync(new GallerySearchRequest("nature"));

        Assert.Equal(key, actualHeader);
        Assert.DoesNotContain(key, actualUrl);
    }

    [Theory]
    [InlineData("rating:sketchy")]
    [InlineData("rating:nsfw")]
    [InlineData("rating:all")]
    public async Task SearchAsync_RequiresApiKeyForNonSafePurity(string query)
    {
        using var client = CreateClient(_ => throw new InvalidOperationException("No HTTP request should be sent."));
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SearchAsync(new GallerySearchRequest(query)));

        Assert.Contains("API key", error.Message);
    }

    [Fact]
    public async Task SearchAsync_UsesRetryAfterForRateLimit()
    {
        using var client = CreateClient(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("rate limited")
            };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        });
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<PictureMobver.Application.Gallery.GalleryHttpException>(
            () => provider.SearchAsync(new GallerySearchRequest("landscape")));

        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(7), error.RetryAfterDelay);
    }

    [Fact]
    public async Task SearchAsync_ReusesReturnedSeedWhenPagingRandomResults()
    {
        var requests = new List<string>();
        using var client = CreateClient(request =>
        {
            var query = request.RequestUri!.Query;
            requests.Add(query);
            var seed = query.Contains("page=1", StringComparison.Ordinal) ? "abc123" : "abc123";
            return JsonResponse($"""{"data":[],"meta":{"current_page":{{(query.Contains("page=1", StringComparison.Ordinal) ? 1 : 2)}},"last_page":4,"per_page":24,"total":80,"seed":"{{seed}}"}}""");
        });
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        await provider.SearchAsync(new GallerySearchRequest("forest sort:random", Page: 1));
        await provider.SearchAsync(new GallerySearchRequest("forest sort:random", Page: 2));

        Assert.Equal(2, requests.Count);
        Assert.Contains("sorting=random", requests[0]);
        Assert.DoesNotContain("seed=", requests[0]);
        Assert.Contains("page=2", requests[1]);
        Assert.Contains("seed=abc123", requests[1]);
    }

    [Fact]
    public async Task SearchAsync_MapsAuthenticationFailureWithoutLeakingApiKey()
    {
        using var client = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var provider = new WallhavenGalleryProvider(
            client, apiKey: "do-not-leak", minimumRequestInterval: TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SearchAsync(new GallerySearchRequest("landscape")));

        Assert.Contains("API key", error.Message);
        Assert.DoesNotContain("do-not-leak", error.Message);
    }

    [Fact]
    public async Task OpenReadAsync_RejectsUntrustedHostsAndNonHttpsUrls()
    {
        using var client = CreateClient(_ => throw new InvalidOperationException("No HTTP request should be sent."));
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.OpenReadAsync(new Uri("https://attacker.example/image.jpg")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.OpenReadAsync(new Uri("http://w.wallhaven.cc/image.jpg")));
    }

    [Fact]
    public async Task OpenReadAsync_ReturnsImageStream()
    {
        using var client = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3])
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") }
            }
        });
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        await using var stream = await provider.OpenReadAsync(
            new Uri("https://w.wallhaven.cc/full/ab/wallhaven-abc123.jpg"));
        var bytes = new byte[3];

        Assert.Equal(3, await stream.ReadAsync(bytes));
        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
    }

    [Fact]
    public async Task SearchAsync_RejectsMalformedPayload()
    {
        using var client = CreateClient(_ => JsonResponse("""{"items":[]}"""));
        using var provider = new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            provider.SearchAsync(new GallerySearchRequest("landscape")));
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) =>
        new(new StubHandler(responseFactory));

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
