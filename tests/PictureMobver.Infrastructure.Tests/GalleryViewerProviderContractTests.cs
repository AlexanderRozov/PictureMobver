using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.Infrastructure.Sources.EHentai;
using PictureMobver.Infrastructure.Sources.Safeboru;
using PictureMobver.Infrastructure.Sources.WallHeaven;
using PictureMobver.Infrastructure.Sources.XProvider;
using PictureMobver.Infrastructure.Sources.Yandere;
using PictureMobver.Infrastructure.Sources.Zerochan;
using PictureMobver.Infrastructure.Sources.Gelboru;
using PictureMobver.Infrastructure.Sources.Rule34;
using PictureMobver.Infrastructure.Sources.SiteWebView;


using System.Net;
using System.Text;
using PictureMobver.Infrastructure.Sources.Pixiv;
using PictureMobver.Infrastructure.Sources.Konchan;
using PictureMobver.Infrastructure.Sources.E621;
using PictureMobver.Infrastructure.Sources.Danboru;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryViewerProviderContractTests
{
    [Fact]
    public void Every_concrete_gallery_source_implements_the_explicit_viewer_contract()
    {
        var missing = typeof(EHentaiGalleryProvider).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } &&
                           typeof(IGallerySourceProvider).IsAssignableFrom(type))
            .Where(type => !typeof(IViewerMediaProvider).IsAssignableFrom(type))
            .Select(type => type.FullName)
            .ToArray();

        Assert.Empty(missing);
    }

    [Theory]
    [InlineData("https://img.rule34.xxx/thumbnails/801.jpg")]
    [InlineData("https://img.rule34.xxx/samples/801.jpg")]
    [InlineData("https://img.rule34.xxx/images/801_thumb.jpg")]
    public void Rule34_webview_rejects_thumbnail_and_sample_urls(string mediaUrl)
    {
        using var provider = new SiteWebViewGalleryProvider(SiteWebViewProfile.Rule34);
        var payload = $"""
            [{
              "itemId":"801",
              "postUrl":"https://rule34.xxx/index.php?page=post&s=view&id=801",
              "previewUrl":"{{mediaUrl}}",
              "mediaUrls":["{{mediaUrl}}"]
            }]
            """;

        Assert.Equal(0, provider.PublishCapturedItems(payload));
        Assert.Equal(0, provider.CapturedImageCount);
    }

    [Fact]
    public void Rule34_webview_accepts_original_image_url()
    {
        using var provider = new SiteWebViewGalleryProvider(SiteWebViewProfile.Rule34);
        const string payload = """
            [{
              "itemId":"801",
              "postUrl":"https://rule34.xxx/index.php?page=post&s=view&id=801",
              "previewUrl":"https://img.rule34.xxx/images/1/801.jpg",
              "mediaUrls":["https://img.rule34.xxx/images/1/801.jpg"]
            }]
            """;

        Assert.Equal(1, provider.PublishCapturedItems(payload));
        Assert.Equal(1, provider.CapturedImageCount);
        Assert.Equal("https://img.rule34.xxx/images/1/801.jpg",
            Assert.Single(provider.DrainPendingDownloadPosts()).FileUrl);
    }

    private static readonly byte[] ExpectedImageBytes = [0xFF, 0xD8, 0xFF, 0xD9];

    public static TheoryData<GalleryProviderContractCase> ProviderCases => new()
    {
        CreateCase("Danbooru", client => new DanbooruGalleryProvider(client),
            "danbooru", 7654321, "cdn.donmai.us",
            """[{"id":7654321,"file_url":"https://cdn.donmai.us/original/12/34/1234567890abcdef.jpg","preview_file_url":"https://cdn.donmai.us/preview/12/34/1234567890abcdef.jpg","tag_string":"contract","image_width":1200,"image_height":800,"file_size":1024,"rating":"s"}]""",
            request => request.RequestUri!.AbsolutePath.EndsWith("/counts/posts.json", StringComparison.Ordinal)
                ? JsonResponse("""{"counts":{"posts":1}}""")
                : null),
        CreateCase("Gelbooru", client => new GelbooruGalleryProvider(client),
            "gelbooru", 321, "img.example.test",
            """{"@attributes":{"count":"1"},"post":[{"id":321,"file_url":"https://img.example.test/images/321.jpg","preview_url":"https://img.example.test/thumbnails/321.jpg","sample_url":"https://img.example.test/samples/321.jpg","tags":"contract","width":1200,"height":800,"file_size":1024,"rating":"safe","image":"321.jpg"}]}"""),
        CreateCase("Safebooru", client => new SafebooruGalleryProvider(client),
            "safebooru", 991, "img.safebooru.org",
            """{"post":[{"id":991,"file_url":"https://img.safebooru.org/images/1/991.jpg","preview_url":"https://img.safebooru.org/thumbnails/thumbnail_991.jpg","sample_url":"https://img.safebooru.org/samples/991.jpg","tags":"contract","width":1200,"height":800,"file_size":1024,"rating":"safe","image":"991.jpg"}]}"""),
        CreateCase("Konachan", client => new KonachanGalleryProvider(client),
            "konachan", 1201, "konachan.com",
            """[{"id":1201,"file_url":"https://konachan.com/image/1201.jpg","preview_url":"https://konachan.com/preview/1201.jpg","sample_url":"https://konachan.com/sample/1201.jpg","tags":"contract","width":1200,"height":800,"file_size":1024,"rating":"s","file_ext":"jpg"}]""",
            isMediaRequest: uri =>
                uri.Host.Equals("konachan.com", StringComparison.OrdinalIgnoreCase) &&
                uri.AbsolutePath.StartsWith("/image/", StringComparison.Ordinal)),
        CreateCase("e621", static client => new E621GalleryProvider(client),
            "e621", 601, "static1.e621.net",
            """{"posts":[{"id":601,"file":{"url":"https://static1.e621.net/data/601.jpg","width":1200,"height":800,"size":1024,"ext":"jpg"},"preview":{"url":"https://static1.e621.net/data/preview/601.jpg"},"sample":{"url":"https://static1.e621.net/data/sample/601.jpg"},"tags":{"general":["contract"]},"rating":"s"}]}""",
            request => request.RequestUri!.AbsolutePath.EndsWith("/posts/count.json", StringComparison.Ordinal)
                ? JsonResponse("""{"count":1}""")
                : null),
        CreateCase("Yandere", client => new YandereGalleryProvider(client),
            "yandere", 701, "files.yande.re",
            """[{"id":701,"file_url":"https://files.yande.re/image/701.jpg","preview_url":"https://files.yande.re/preview/701.jpg","sample_url":"https://files.yande.re/sample/701.jpg","tags":"contract","width":1200,"height":800,"file_size":1024,"rating":"s","file_ext":"jpg"}]"""),
        CreateCase("Rule34", client =>
            {
                var provider = new Rule34GalleryProvider(client);
                provider.SetCredentials("contract-api-key", "12345");
                return provider;
            },
            "rule34", 801, "img.rule34.xxx",
            """{"@attributes":{"count":"1"},"post":[{"id":801,"file_url":"https://img.rule34.xxx/images/1/801.jpg","preview_url":"https://img.rule34.xxx/thumbnails/801.jpg","sample_url":"https://img.rule34.xxx/samples/801.jpg","tags":"contract","width":1200,"height":800,"file_size":1024,"rating":"safe","image":"801.jpg"}]}"""),
        CreateCase("Wallhaven", client => new WallhavenGalleryProvider(client, minimumRequestInterval: TimeSpan.Zero),
            "wallhaven", null, "w.wallhaven.cc",
            """{"data":[{"id":"abc123","path":"https://w.wallhaven.cc/full/abc123/wallhaven-abc123.jpg","purity":"sfw","dimension_x":1200,"dimension_y":800,"file_size":1024,"file_type":"image/jpeg","thumbs":{"small":"https://th.wallhaven.cc/small/abc123.jpg","large":"https://th.wallhaven.cc/large/abc123.jpg"},"tags":[{"name":"contract"}]}],"meta":{"current_page":1,"last_page":1,"per_page":24,"total":1}}"""),
        CreateCase("Zerochan", client => new ZerochanGalleryProvider(client),
            "zerochan", 98765, "static.zerochan.net",
            """{"items":[{"id":98765,"full":"https://static.zerochan.net/contract.full.98765.jpg","url":"https://static.zerochan.net/contract.600.98765.jpg","width":1200,"height":800,"size":1024,"rating":"safe","tags":["contract"]}],"total":1,"page":1,"limit":20}"""),
        CreateCase("X", client => new XWebViewGalleryProvider(client),
            "x", null, "pbs.twimg.com", "[]",
            seed: provider =>
            {
                var xProvider = Assert.IsType<XWebViewGalleryProvider>(provider);
                var capture = """
                    [{
                      "tweetId":"1234567890123456789",
                      "postUrl":"https://x.com/contract/status/1234567890123456789",
                      "author":"contract",
                      "text":"contract post",
                      "mediaUrls":["https://pbs.twimg.com/media/contract-image?format=jpg"],
                      "isQuoted":false
                    }]
                    """;
                Assert.Equal(1, xProvider.PublishCapturedPosts(capture));
            }),
        CreateCase("Pixiv", client => new PixivGalleryProvider(client),
            "pixiv", 123, "i.pximg.net",
            """{"error":false,"body":{"illustManga":{"data":[{"id":"123","title":"Contract","userName":"Artist","url":"https://i.pximg.net/c/250x250_80_a2/img-master/img/2025/01/01/00/00/00/123_p0_master1200.jpg","width":1200,"height":1600,"tags":{"tags":[{"tag":"contract"}]}}],"total":1,"lastPage":1}}}""",
            request => request.RequestUri!.AbsolutePath.EndsWith("/pages", StringComparison.Ordinal)
                ? JsonResponse("""{"error":false,"body":[{"urls":{"original":"https://i.pximg.net/img-original/123_p0.jpg"}},{"urls":{"original":"https://i.pximg.net/img-original/123_p1.jpg"}}]}""")
                : null,
            expectedMediaCount: 2),
        CreateCase("E-Hentai", client => new EHentaiGalleryProvider(client),
            "e-hentai", 123, "cdn.example.test", string.Empty,
            request =>
            {
                var uri = request.RequestUri!;
                if (!uri.Host.Equals("e-hentai.org", StringComparison.OrdinalIgnoreCase))
                    return null;
                if (uri.AbsolutePath == "/")
                    return HtmlResponse("<table><tr><td><a href='/g/123/token/'><div class='glink'>Contract Gallery</div></a></td></tr></table>");
                if (uri.AbsolutePath.StartsWith("/g/", StringComparison.Ordinal))
                    return HtmlResponse("<div class='gpc'>Showing 1 - 2 of 2 images</div><a href='/s/page1/123-1'>1</a><a href='/s/page2/123-2'>2</a>");
                if (uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal))
                {
                    var suffix = uri.AbsolutePath.Contains("page2", StringComparison.Ordinal) ? "2" : "1";
                    return HtmlResponse($"<html><img id='img' src='https://cdn.example.test/image-{suffix}.jpg'></html>");
                }
                return null;
            },
            expectedMediaCount: 2)
    };

    [Theory]
    [MemberData(nameof(ProviderCases))]
    public async Task Search_contract_returns_posts_owned_by_the_provider(
        GalleryProviderContractCase providerCase)
    {
        using var client = CreateClient(providerCase);
        var provider = providerCase.CreateProvider(client);
        using var providerLifetime = provider as IDisposable;
        providerCase.Seed?.Invoke(provider);

        var page = await provider.SearchAsync(new GallerySearchRequest("contract", PageSize: 20));

        var post = Assert.Single(page.Posts);
        Assert.Equal(providerCase.SourceId, provider.SourceId);
        Assert.Equal(provider.SourceId, post.SourceId);
        if (providerCase.ExpectedPostId is { } expectedPostId)
            Assert.Equal(expectedPostId, post.Id);
        else
            Assert.True(post.Id > 0);
        Assert.True(page.Page >= 1);
    }

    [Theory]
    [MemberData(nameof(ProviderCases))]
    public async Task Viewer_contract_reports_count_and_opens_every_supported_media_index(
        GalleryProviderContractCase providerCase)
    {
        using var client = CreateClient(providerCase);
        var provider = providerCase.CreateProvider(client);
        using var providerLifetime = provider as IDisposable;
        providerCase.Seed?.Invoke(provider);
        var page = await provider.SearchAsync(new GallerySearchRequest("contract", PageSize: 20));
        var post = Assert.Single(page.Posts);

        Assert.Equal(providerCase.ExpectedMediaCount, await provider.GetViewerMediaCountAsync(post));

        for (var mediaIndex = 0; mediaIndex < providerCase.ExpectedMediaCount; mediaIndex++)
        {
            await using var stream = await provider.OpenViewerReadAsync(post, mediaIndex);
            using var image = new MemoryStream();
            await stream.CopyToAsync(image);
            Assert.Equal(ExpectedImageBytes, image.ToArray());
        }

        if (providerCase.ExpectedMediaCount == 1)
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => provider.OpenViewerReadAsync(post, 1));
        }
    }

    [Theory]
    [MemberData(nameof(ProviderCases))]
    public async Task Search_contract_honors_cancellation(
        GalleryProviderContractCase providerCase)
    {
        using var client = CreateClient(providerCase);
        var provider = providerCase.CreateProvider(client);
        using var providerLifetime = provider as IDisposable;
        providerCase.Seed?.Invoke(provider);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.SearchAsync(new GallerySearchRequest("contract"), cancellation.Token));
    }

    private static GalleryProviderContractCase CreateCase(
        string name,
        Func<HttpClient, IGallerySourceProvider> createProvider,
        string sourceId,
        long? expectedPostId,
        string mediaHost,
        string searchJson,
        Func<HttpRequestMessage, HttpResponseMessage?>? specialResponse = null,
        Action<IGallerySourceProvider>? seed = null,
        Func<Uri, bool>? isMediaRequest = null,
        int expectedMediaCount = 1) =>
        new(name, createProvider, sourceId, expectedPostId, mediaHost, expectedMediaCount,
            request =>
            {
                var uri = request.RequestUri!;
                var special = specialResponse?.Invoke(request);
                if (special is not null)
                    return special;
                if (isMediaRequest?.Invoke(uri) ??
                    uri.Host.Equals(mediaHost, StringComparison.OrdinalIgnoreCase))
                    return ImageResponse();
                return JsonResponse(searchJson);
            },
            seed);

    private static HttpClient CreateClient(GalleryProviderContractCase providerCase) =>
        new(new GalleryProviderContractHandler(providerCase.Respond));

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage HtmlResponse(string html) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        };

    private static HttpResponseMessage ImageResponse() =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ExpectedImageBytes)
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") }
            }
        };
}

public sealed record GalleryProviderContractCase(
    string Name,
    Func<HttpClient, IGallerySourceProvider> CreateProvider,
    string SourceId,
    long? ExpectedPostId,
    string MediaHost,
    int ExpectedMediaCount,
    Func<HttpRequestMessage, HttpResponseMessage> Respond,
    Action<IGallerySourceProvider>? Seed = null);

internal sealed class GalleryProviderContractHandler(
    Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(responseFactory(request));
    }
}
