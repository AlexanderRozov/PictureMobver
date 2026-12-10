using System.Net.Http;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources.Pinterest;

namespace PictureMobver.Infrastructure.Tests;

public sealed class PinterestWebViewGalleryProviderTests
{
    [Fact]
    public async Task Captured_pin_is_normalized_and_deduplicated()
    {
        using var client = new HttpClient(new StubHandler());
        using var provider = new PinterestWebViewGalleryProvider(client);
        const string payload = """
        [{
          "pinId":"123456789",
          "postUrl":"https://www.pinterest.com/pin/123456789/",
          "title":"Concept art",
          "description":"Character reference",
          "mediaUrls":["https://i.pinimg.com/736x/aa/bb/image.webp"]
        }]
        """;

        Assert.Equal(1, provider.PublishCapturedPins(payload));
        Assert.Equal(0, provider.PublishCapturedPins(payload));

        var page = await provider.SearchAsync(new GallerySearchRequest(string.Empty, Page: 1, PageSize: 20));
        var post = Assert.Single(page.Posts);
        Assert.Equal("pinterest-webview", post.SourceId);
        Assert.Equal("https://i.pinimg.com/originals/aa/bb/image.webp", post.FileUrl);
        Assert.Equal("https://i.pinimg.com/236x/aa/bb/image.webp", post.PreviewUrl);
        Assert.Equal("https://www.pinterest.com/pin/123456789/", post.SourcePostUrl);
    }

    [Fact]
    public void Non_pinterest_media_host_is_rejected()
    {
        using var provider = new PinterestWebViewGalleryProvider(new HttpClient(new StubHandler()));
        const string payload = """
        [{
          "pinId":"987654321",
          "mediaUrls":["https://example.com/image.jpg"]
        }]
        """;

        Assert.Equal(0, provider.PublishCapturedPins(payload));
        Assert.Equal(0, provider.CapturedImageCount);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new NotSupportedException("No HTTP requests are expected in these capture tests.");
    }
}
