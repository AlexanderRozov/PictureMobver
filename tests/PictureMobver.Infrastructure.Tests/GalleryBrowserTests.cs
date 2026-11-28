using System.Net;
using System.Text;
using PictureMobver.Core.Models;
using PictureMobver.Core.Abstractions;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.Infrastructure.Downloads;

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
    public async Task DanbooruProvider_PostFiltersAdditionalTagsAndCachesPages()
    {
        const string json = """
        [
          { "id": 1, "file_url": "https://cdn.example.test/1.jpg", "tag_string": "blue_hair green_eyes" },
          { "id": 2, "file_url": "https://cdn.example.test/2.jpg", "tag_string": "blue_hair" },
          { "id": 3, "file_url": "https://cdn.example.test/3.jpg", "tag_string": "blue_hair green_eyes furry" }
        ]
        """;
        var requests = new List<string>();
        using var client = new HttpClient(new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.Query);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var first = await provider.SearchAsync(new GallerySearchRequest("blue_hair green_eyes -furry", Page: 1, PageSize: 1));
        var second = await provider.SearchAsync(new GallerySearchRequest("blue_hair green_eyes -furry", Page: 2, PageSize: 1));

        Assert.Equal(1, Assert.Single(first.Posts).Id);
        Assert.Empty(second.Posts);
        Assert.Single(requests);
        Assert.Contains("tags=blue_hair", requests[0]);
    }

    [Fact]
    public async Task DanbooruProvider_AppliesOrTagGroupsAndRatingFiltersLocally()
    {
        const string json = """
        [
          { "id": 10, "file_url": "https://cdn.example.test/10.jpg", "tag_string": "blue_hair", "rating": "g" },
          { "id": 11, "file_url": "https://cdn.example.test/11.jpg", "tag_string": "red_hair", "rating": "s" },
          { "id": 12, "file_url": "https://cdn.example.test/12.jpg", "tag_string": "red_hair", "rating": "e" },
          { "id": 13, "file_url": "https://cdn.example.test/13.jpg", "tag_string": "green_hair", "rating": "g" }
        ]
        """;
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(
            new GallerySearchRequest("~blue_hair ~red_hair rating:safe", PageSize: 10));

        Assert.Equal(new long[] { 10, 11 }, page.Posts.Select(x => x.Id));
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


    [Fact]
    public async Task DownloadQueue_SkipsQueuedDuplicates_AndRequeuesCompletedFilesThatWentMissing()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var queuePath = Path.Combine(directory, "queue.json");
        var destination = Path.Combine(directory, "downloads");
        var post = new GalleryPost("danbooru", 456, "https://example.test/p.jpg",
            "https://example.test/f.jpg", ["tag"], 100, 100, 2048, "s", ".jpg");

        try
        {
            var queue = new GalleryDownloadQueue(queuePath);
            Assert.Equal(1, await queue.EnqueueAsync([post], destination));
            Assert.Equal(0, await queue.EnqueueAsync([post], destination));

            var provider = new FakeGalleryProvider();
            await queue.ProcessPendingAsync(provider);
            Assert.Equal(GalleryDownloadStatus.Completed, Assert.Single(queue.Items).Status);
            Assert.Equal(1, provider.DownloadCount);

            File.Delete(Assert.Single(queue.Items).DownloadedPath!);
            var restored = new GalleryDownloadQueue(queuePath);
            await restored.LoadAsync();

            Assert.Equal(GalleryDownloadStatus.Pending, Assert.Single(restored.Items).Status);
            Assert.Equal(0, await restored.EnqueueAsync([post], destination));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FakeGalleryProvider : IGallerySourceProvider
    {
        public string SourceId => "danbooru";
        public string DisplayName => "Fake Danbooru";
        public int DownloadCount { get; private set; }

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(destinationDirectory);
            var path = Path.Combine(destinationDirectory, $"danbooru_{post.Id}.jpg");
            File.WriteAllBytes(path, [1, 2, 3]);
            DownloadCount++;
            return Task.FromResult(path);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
