using System.Net;
using System.Text;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryBrowserTests
{
    [Fact]
    public async Task DanbooruProvider_MapsPostMetadataAndTags()
    {
        const string json = """
        [{
          "id": 42,
          "file_url": "https://cdn.example.test/images/42.png",
          "large_file_url": "https://cdn.example.test/preview/42.jpg",
          "tag_string": "blue_hair smile",
          "image_width": 1200,
          "image_height": 800,
          "file_size": 345678,
          "rating": "s"
        }]
        """;
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var result = await provider.SearchAsync(new GallerySearchRequest("blue_hair", PageSize: 1));

        var post = Assert.Single(result.Posts);
        Assert.Equal(42, post.Id);
        Assert.Equal("danbooru", post.SourceId);
        Assert.Equal(new[] { "blue_hair", "smile" }, post.Tags);
        Assert.Equal(1200, post.Width);
        Assert.Equal(800, post.Height);
        Assert.Equal("s", post.Rating);
        Assert.Equal("https://cdn.example.test/preview/42.jpg", post.PreviewUrl);
    }

    [Fact]
    public void DanbooruProvider_RejectsNonHttpsBaseUrl()
    {
        Assert.Throws<ArgumentException>(() => new DanbooruGalleryProvider(new HttpClient(), "http://example.test"));
    }

    [Fact]
    public async Task DownloadQueue_PersistsAndRestoresPendingPosts()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "queue.json");
        var post = new GalleryPost("danbooru", 123, "https://example.test/p.jpg",
            "https://example.test/f.jpg", ["tag"], 100, 100, 2048, "s", ".jpg");

        try
        {
            var first = new GalleryDownloadQueue(path);
            Assert.Equal(1, await first.EnqueueAsync([post], directory));

            var restored = new GalleryDownloadQueue(path);
            await restored.LoadAsync();

            var item = Assert.Single(restored.Items);
            Assert.Equal(123, item.PostId);
            Assert.Equal(GalleryDownloadStatus.Pending, item.Status);
            Assert.Equal(directory, item.DestinationDirectory);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
