using System.Net;
using PictureMobver.Infrastructure.Sources.SiteWebView;
using Xunit;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SiteWebViewGalleryProviderTests
{
    [Fact]
    public void Zerochan_capture_is_normalized_and_deduplicated()
    {
        using var client = new HttpClient(new StubHandler());
        using var provider = new SiteWebViewGalleryProvider(SiteWebViewProfile.Zerochan, client);
        const string payload = """
            [
              {
                "itemId": "123456",
                "postUrl": "https://www.zerochan.net/123456",
                "title": "Test artwork",
                "description": "Character",
                "tags": ["anime", "character"],
                "mediaUrls": ["https://static.zerochan.net/Test.full.123456.jpg"]
              },
              {
                "itemId": "123456",
                "postUrl": "https://www.zerochan.net/123456",
                "mediaUrls": ["https://static.zerochan.net/Test.full.123456.jpg"]
              }
            ]
            """;

        Assert.Equal(1, provider.PublishCapturedItems(payload));
        Assert.Equal(0, provider.PublishCapturedItems(payload));
        var post = Assert.Single(provider.DrainPendingDownloadPosts());
        Assert.Equal("zerochan-webview", post.SourceId);
        Assert.Equal("https://www.zerochan.net/123456", post.SourcePostUrl);
        Assert.Contains("anime", post.Tags);
    }

    [Fact]
    public void Rule34_capture_accepts_site_cdn_and_rejects_foreign_hosts()
    {
        using var client = new HttpClient(new StubHandler());
        using var provider = new SiteWebViewGalleryProvider(SiteWebViewProfile.Rule34, client);
        const string payload = """
            [
              {
                "itemId": "987",
                "postUrl": "https://rule34.xxx/index.php?page=post&s=view&id=987",
                "title": "Test post",
                "mediaUrls": [
                  "https://us.rule34.xxx/images/abcdef.jpg",
                  "https://evil.example/image.jpg"
                ]
              }
            ]
            """;

        Assert.Equal(1, provider.PublishCapturedItems(payload));
        var post = Assert.Single(provider.DrainPendingDownloadPosts());
        Assert.Equal("rule34-webview", post.SourceId);
        Assert.Equal("https://us.rule34.xxx/images/abcdef.jpg", post.FileUrl);
    }

    [Fact]
    public void Non_https_or_non_image_media_is_rejected()
    {
        using var client = new HttpClient(new StubHandler());
        using var provider = new SiteWebViewGalleryProvider(SiteWebViewProfile.Zerochan, client);
        const string payload = """
            [
              {
                "itemId": "1",
                "postUrl": "https://www.zerochan.net/1",
                "mediaUrls": [
                  "http://static.zerochan.net/image.jpg",
                  "https://static.zerochan.net/page.html",
                  "https://evil.example/image.jpg"
                ]
              }
            ]
            """;

        Assert.Equal(0, provider.PublishCapturedItems(payload));
        Assert.Empty(provider.DrainPendingDownloadPosts());
    }


    [Fact]
    public void Same_media_url_from_different_posts_is_queued_once()
    {
        using var client = new HttpClient(new StubHandler());
        using var provider = new SiteWebViewGalleryProvider(SiteWebViewProfile.Zerochan, client);
        const string payload = """
            [
              { "itemId": "10", "postUrl": "https://www.zerochan.net/10",
                "mediaUrls": ["https://static.zerochan.net/shared.jpg"] },
              { "itemId": "11", "postUrl": "https://www.zerochan.net/11",
                "mediaUrls": ["https://static.zerochan.net/shared.jpg"] }
            ]
            """;

        Assert.Equal(1, provider.PublishCapturedItems(payload));
        Assert.Single(provider.DrainPendingDownloadPosts());
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The test must not perform an HTTP request.");
    }
}
