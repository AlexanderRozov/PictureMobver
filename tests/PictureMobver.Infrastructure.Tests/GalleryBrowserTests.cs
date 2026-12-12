using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using PictureMobver.Infrastructure.Sources.Danboru;
using PictureMobver.Infrastructure.Sources.E621;
using PictureMobver.Infrastructure.Sources.EHentai;
using PictureMobver.Infrastructure.Sources.Gelboru;
using PictureMobver.Infrastructure.Sources.Rule34;
using PictureMobver.Infrastructure.Sources.Yandere;
using System.Net;
using System.Text;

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
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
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
    public async Task DanbooruProvider_KeepsPostsWhenOriginalFileUrlIsMissing()
    {
        const string json = """
        [
          {
            "id": 501,
            "file_url": null,
            "preview_file_url": "https://cdn.example.test/preview/501.jpg",
            "tag_string": "belldandy",
            "image_width": 320,
            "image_height": 240,
            "rating": "g"
          },
          {
            "id": 502,
            "file_url": null,
            "preview_file_url": null,
            "large_file_url": null,
            "tag_string": "belldandy"
          }
        ]
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/counts/posts.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"counts":{"posts":2}}""", Encoding.UTF8, "application/json")
                };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("belldandy", PageSize: 10));

        Assert.Equal(2, page.Posts.Count);
        Assert.Equal(new long[] { 501, 502 }, page.Posts.Select(post => post.Id));
        Assert.Equal("https://cdn.example.test/preview/501.jpg", page.Posts[0].PreviewUrl);
        Assert.Equal("https://cdn.example.test/preview/501.jpg", page.Posts[0].FileUrl);
        Assert.True(page.Posts[0].IsSample);
        Assert.Equal(string.Empty, page.Posts[1].PreviewUrl);
        Assert.Equal(string.Empty, page.Posts[1].FileUrl);
    }

    [Fact]
    public async Task DanbooruProvider_ReturnsExactPostCountForSourceSupportedQuery()
    {
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/counts/posts.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"counts":{"posts":1234}}""", Encoding.UTF8, "application/json")
                };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""[{"id":1,"file_url":"https://cdn.example.test/1.jpg","tag_string":"taimanin_(series)"}]""", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("taimanin_(series)", PageSize: 50));

        Assert.Equal(1234, page.TotalCount);
        Assert.True(page.IsTotalCountExact);
        Assert.Equal(25, page.TotalPages);
    }

    [Fact]
    public async Task DanbooruProvider_MarksCountApproximateWhenLocalFiltersAreApplied()
    {
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/counts/posts.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"counts":{"posts":1234}}""", Encoding.UTF8, "application/json")
                };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""[{"id":1,"file_url":"https://cdn.example.test/1.jpg","tag_string":"taimanin_(series)"}]""", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("taimanin_(series) rating:safe", PageSize: 50));

        Assert.Equal(1234, page.TotalCount);
        Assert.False(page.IsTotalCountExact);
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
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.Query.Contains("limit=", StringComparison.Ordinal))
                requests.Add(request.RequestUri.Query);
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
          { "id": 11, "file_url": "https://cdn.example.test/11.jpg", "tag_string": "red_hair", "rating": "g" },
          { "id": 12, "file_url": "https://cdn.example.test/12.jpg", "tag_string": "red_hair", "rating": "e" },
          { "id": 13, "file_url": "https://cdn.example.test/13.jpg", "tag_string": "green_hair", "rating": "g" }
        ]
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(
            new GallerySearchRequest("~blue_hair ~red_hair rating:safe", PageSize: 10));

        Assert.Equal(new long[] { 10, 11 }, page.Posts.Select(x => x.Id));
    }

    [Fact]
    public async Task GelbooruProvider_MapsDapiPosts()
    {
        const string json = """
        {"post":[{"id":91,"file_url":"https://img.example.test/91.png","preview_url":"https://img.example.test/91-preview.jpg","sample_url":"https://img.example.test/sample/91.jpg","tags":"cat blue_eyes","width":640,"height":480,"file_size":1234,"rating":"safe","image":"png"}]}
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("cat", PageSize: 10));

        var post = Assert.Single(page.Posts);
        Assert.Equal("gelbooru", post.SourceId);
        Assert.Equal(91, post.Id);
        Assert.Equal(new[] { "cat", "blue_eyes" }, post.Tags);
        Assert.Equal("https://img.example.test/91-preview.jpg", post.PreviewUrl);
        Assert.Equal("https://img.example.test/sample/91.jpg", post.SampleUrl);
    }

    [Fact]
    public async Task GelbooruProvider_FallsBackToSampleWhenOriginalReturns404()
    {
        const string json = """
        {"post":[{"id":911,"file_url":"https://img.example.test/original/911.png","preview_url":"https://img.example.test/preview/911.jpg","sample_url":"https://img.example.test/sample/911.jpg","tags":"cat","width":640,"height":480,"file_size":4,"rating":"safe","image":"911.png"}]}
        """;
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var requests = new List<string>();
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            if (url.Contains("json=1", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            if (url.EndsWith("/original/911.png", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (url.EndsWith("/sample/911.jpg", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1, 2, 3, 4])
                };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        using var provider = new GelbooruGalleryProvider(client);

        try
        {
            var post = Assert.Single((await provider.SearchAsync(new GallerySearchRequest("cat"))).Posts);
            var downloaded = await provider.DownloadAsync(post, directory);

            Assert.EndsWith("gelbooru_911_sample.jpg", downloaded);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(downloaded));
            Assert.Contains(requests, url => url.EndsWith("/original/911.png", StringComparison.Ordinal));
            Assert.Contains(requests, url => url.EndsWith("/sample/911.jpg", StringComparison.Ordinal));
            Assert.Contains(requests, url => url.Contains("page=post&s=view&id=911", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GelbooruProvider_ResolvesOriginalCandidatesFromPostPageAfterIndexedUrl404()
    {
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri.Contains("page=post&s=view&id=779", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<a id="image" href="//img.example.test/images/original.png"><img src="https://img.example.test/sample.webp" /></a>""",
                        Encoding.UTF8, "text/html")
                };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        using var provider = new GelbooruGalleryProvider(client);
        var post = new GalleryPost("gelbooru", 779, "https://img.example.test/preview.jpg",
            "https://img.example.test/missing.jpg", ["cat"], 100, 100, 4, "safe", ".jpg");

        var candidates = await provider.ResolveOriginalMediaUrlsAsync(post);

        Assert.Equal(2, candidates.Count);
        Assert.Equal("https://img.example.test/images/original.png", candidates[0].AbsoluteUri);
        Assert.Equal("https://img.example.test/sample.webp", candidates[1].AbsoluteUri);
    }

    [Fact]
    public async Task GelbooruProvider_ResolvesOriginalExtensionAfterHtmlFallbackUrlReturns404()
    {
        var requests = new List<string>();
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            requests.Add(url);
            if (url.EndsWith("/guessed.jpg", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (url.Contains("page=post&s=view&id=77", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<a id="image" href="//img.example.test/images/original.png"><img src="https://img.example.test/sample.png" /></a>""",
                        Encoding.UTF8, "text/html")
                };
            if (url.EndsWith("/original.png", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        using var provider = new GelbooruGalleryProvider(client);
        var post = new GalleryPost("gelbooru", 77, "https://img.example.test/preview.jpg",
            "https://img.example.test/guessed.jpg", ["cat"], 100, 100, 4, "safe", ".jpg");

        try
        {
            var path = await provider.DownloadWithProgressAsync(post, directory, null);
            Assert.EndsWith(".png", path);
            Assert.Contains(requests, x => x.Contains("page=post&s=view&id=77", StringComparison.Ordinal));
            Assert.Contains(requests, x => x.EndsWith("/original.png", StringComparison.Ordinal));
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GelbooruProvider_ResolvesOriginalFromNestedImageSrcAfter404()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            if (url.EndsWith("/missing.jpg", StringComparison.Ordinal) ||
                url.EndsWith("/stale.jpg", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (url.Contains("page=post&s=view&id=78", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<html><a id="image" href="https://img.example.test/stale.jpg"><img src="https://img.example.test/original.webp" /></a></html>""",
                        Encoding.UTF8, "text/html")
                };
            if (url.EndsWith("/original.webp", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([5, 6, 7, 8])
                };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        using var provider = new GelbooruGalleryProvider(client);
        var post = new GalleryPost("gelbooru", 78, "https://img.example.test/preview.jpg",
            "https://img.example.test/missing.jpg", ["cat"], 100, 100, 4, "safe", ".jpg");

        try
        {
            var path = await provider.DownloadWithProgressAsync(post, directory, null);

            Assert.EndsWith(".webp", path);
            Assert.Equal(new byte[] { 5, 6, 7, 8 }, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GelbooruProvider_MarksPostPageSampleAsSampleAndDoesNotDownloadItTwice()
    {
        const string json = """
        {"post":[{"id":912,"file_url":"https://img.example.test/original/912.png","preview_url":"https://img.example.test/preview/912.jpg","sample_url":"https://img.example.test/sample/912.jpg","tags":"cat","image":"912.png"}]}
        """;
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var requests = new List<string>();
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            if (url.Contains("json=1", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            if (url.EndsWith("/original/912.png", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (url.Contains("page=post&s=view&id=912", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<a id="image" href="https://img.example.test/original/912.png"><img src="https://img.example.test/sample/912.jpg"></a>""",
                        Encoding.UTF8, "text/html")
                };
            if (url.EndsWith("/sample/912.jpg", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([9, 8, 7, 6])
                };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        using var provider = new GelbooruGalleryProvider(client);

        try
        {
            var post = Assert.Single((await provider.SearchAsync(new GallerySearchRequest("cat"))).Posts);
            var path = await provider.DownloadWithProgressAsync(post, directory, null);

            Assert.EndsWith("gelbooru_912_sample.jpg", path);
            Assert.Equal(new byte[] { 9, 8, 7, 6 }, await File.ReadAllBytesAsync(path));
            Assert.Single(requests.Where(url => url.EndsWith("/sample/912.jpg", StringComparison.Ordinal)));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GelbooruProvider_UsesPostPageFallbackForResumableDownloads()
    {
        const string json = """
        {"post":[{"id":913,"file_url":"https://img.example.test/original/913.png","preview_url":"https://img.example.test/preview/913.jpg","sample_url":"https://img.example.test/sample/913.jpg","tags":"cat","image":"913.png"}]}
        """;
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("json=1", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            if (url.EndsWith("/original/913.png", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (url.Contains("page=post&s=view&id=913", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<a id="image" href="https://img.example.test/original/913.png"><img src="https://img.example.test/sample/913.jpg"></a>""",
                        Encoding.UTF8, "text/html")
                };
            if (url.EndsWith("/sample/913.jpg", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1, 3, 5, 7])
                };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        using var provider = new GelbooruGalleryProvider(client);

        try
        {
            var post = Assert.Single((await provider.SearchAsync(new GallerySearchRequest("cat"))).Posts);
            var path = await provider.DownloadResumableAsync(post, directory, null);

            Assert.EndsWith("gelbooru_913_sample.jpg", path);
            Assert.Equal(new byte[] { 1, 3, 5, 7 }, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GelbooruProvider_ReadsTotalCountFromXmlResponse()
    {
        const string xml = """
        <posts count="421"><post id="94" file_url="https://img.example.test/94.jpg" preview_url="https://img.example.test/94-preview.jpg" tags="cat" width="640" height="480" file_size="1234" rating="safe" image="94.jpg" /></posts>
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(xml, Encoding.UTF8, "application/xml")
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("cat", PageSize: 10));

        Assert.Equal(421, page.TotalCount);
        Assert.True(page.IsTotalCountExact);
        Assert.Equal(43, page.TotalPages);
    }

    [Fact]
    public async Task GelbooruProvider_FallsBackToXmlAndNormalizesOrderModifier()
    {
        const string xml = """
        <posts count="1"><post id="94" file_url="https://img.example.test/94.jpg" preview_url="https://img.example.test/94-preview.jpg" tags="cat blue_eyes" width="640" height="480" file_size="1234" rating="safe" image="94.jpg" /></posts>
        """;
        var requests = new List<string>();
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requests.Add(request.RequestUri!.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(xml, Encoding.UTF8, "application/xml")
            };
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("cat order:score", Page: 2, PageSize: 10));

        var post = Assert.Single(page.Posts);
        Assert.Equal(94, post.Id);
        Assert.Equal(new[] { "cat", "blue_eyes" }, post.Tags);
        Assert.Equal(2, requests.Count);
        Assert.Contains("pid=1", requests[0]);
        Assert.Contains("sort%3Ascore", requests[0]);
    }

    [Fact]
    public async Task GelbooruProvider_FallsBackToHtmlWhenDapiRequiresAuthentication()
    {
        const string html = """
        <div class="thumbnail-preview"><span id="s123"><a id="p123" href="//gelbooru.com/index.php?page=post&amp;s=view&amp;id=123"><img src="https://simg3.gelbooru.com/thumbnails/2f/d8/thumbnail_2fd892ef1143793644e0b8f38e1c8849.jpg" title="cat blue_eyes" class="preview" /></a></span></div>
        """;
        var requests = new List<string>();
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requests.Add(request.RequestUri!.ToString());
            if (request.RequestUri!.Query.Contains("page=dapi", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("cat", PageSize: 42));

        var post = Assert.Single(page.Posts);
        Assert.Equal(123, post.Id);
        Assert.Equal(new[] { "cat", "blue_eyes" }, post.Tags);
        Assert.Contains("/images/2f/d8/2fd892ef1143793644e0b8f38e1c8849.jpg", post.FileUrl);
        Assert.Contains("page=post", requests[1]);
    }

    [Fact]
    public async Task Rule34Provider_UsesRule34DapiEndpoint()
    {
        const string json = """
        {"post":[{"id":95,"file_url":"https://img.example.test/95.jpg","preview_url":"https://img.example.test/95-preview.jpg","tags":"cat","width":320,"height":240,"file_size":123,"rating":"safe","image":"95.jpg"}]}
        """;
        string? requestedUrl = null;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requestedUrl = request.RequestUri!.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new Rule34GalleryProvider(client);
        provider.SetCredentials("test-api-key", "12345");

        var page = await provider.SearchAsync(new GallerySearchRequest("cat", PageSize: 10));

        Assert.Equal("rule34", Assert.Single(page.Posts).SourceId);
        Assert.Contains("api.rule34.xxx/index.php", requestedUrl);
        Assert.Contains("api_key=test-api-key", requestedUrl);
        Assert.Contains("user_id=12345", requestedUrl);
    }

    [Fact]
    public async Task Rule34Provider_DoesNotFallbackToBlockedHtmlAfterApi403()
    {
        var requestCount = 0;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("Forbidden")
            };
        }));
        using var provider = new Rule34GalleryProvider(client);
        provider.SetCredentials("valid-looking-key", "12345");

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.SearchAsync(new GallerySearchRequest("cat")));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Contains("Rule34 rejected the API credentials", error.Message);
        Assert.Equal(1, requestCount);
    }

    [Fact]
    public async Task Rule34Provider_RequiresCredentialsBeforeMakingRequests()
    {
        var requestCount = 0;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"post":[]}""", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new Rule34GalleryProvider(client);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.SearchAsync(new GallerySearchRequest("cat")));

        Assert.Contains("API credentials", error.Message);
        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task GelbooruProvider_DoesNotFanOutAcrossFallbackEndpointsAfterRateLimit()
    {
        var requestCount = 0;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.SearchAsync(new GallerySearchRequest("taimanin", Page: 1, PageSize: 42)));

        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.Equal(1, requestCount);
    }

    [Fact]
    public async Task GelbooruProvider_AcceptsIdCursorForSearchesBeyondServerWindow()
    {
        const string html = """
        <div class="thumbnail-preview"><a id="p124">
          <img src="//simg3.gelbooru.com/thumbnails/aa/bb/thumbnail_aabb.jpg" title="taimanin" />
        </a></div>
        """;
        string? htmlQuery = null;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.Query.Contains("page=dapi", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);

            htmlQuery = Uri.UnescapeDataString(request.RequestUri.Query);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var page = await provider.SearchAsync(
            new GallerySearchRequest("taimanin id:<125 sort:id:desc", Page: 1, PageSize: 42));

        Assert.Equal(124, Assert.Single(page.Posts).Id);
        Assert.Contains("id:<125", htmlQuery);
        Assert.Contains("sort:id:desc", htmlQuery);
    }

    [Fact]
    public async Task GelbooruProvider_ParsesLazyLoadedHtmlThumbnailsAndPagination()
    {
        const string html = """
        <div class="thumbnail-preview"><span>
          <a id="p123" href="/index.php?page=post&amp;s=view&amp;id=123">
            <img data-src="//simg3.gelbooru.com/thumbnails/aa/bb/thumbnail_aabb.jpg"
                 title="taimanin blue_eyes" class="preview" />
          </a>
        </span></div>
        <div class="pagination">
          <a href="index.php?page=post&amp;pid=0">1</a>
          <a href="index.php?page=post&amp;pid=42">2</a>
          <a href="index.php?page=post&amp;pid=84">3</a>
        </div>
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.Query.Contains("page=dapi", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("taimanin", Page: 2, PageSize: 42));

        var post = Assert.Single(page.Posts);
        Assert.Equal(123, post.Id);
        Assert.Contains("simg3.gelbooru.com", post.PreviewUrl);
        Assert.Equal(new[] { "taimanin", "blue_eyes" }, post.Tags);
        Assert.True(page.HasMore);
        Assert.Equal(3, page.TotalPages);
        Assert.False(page.IsTotalCountExact);
    }

    [Fact]
    public async Task GelbooruHtmlFallback_UsesFixed42PostOffsetRegardlessOfUiBatchSize()
    {
        const string html = """
        <div class="thumbnail-preview"><a id="p123">
          <img src="//simg3.gelbooru.com/thumbnails/aa/bb/thumbnail_aabb.jpg" title="cat" />
        </a></div>
        <div class="pagination">
          <a href="index.php?page=post&amp;pid=0">1</a>
          <a href="index.php?page=post&amp;pid=42">2</a>
          <a href="index.php?page=post&amp;pid=84">3</a>
        </div>
        """;
        var requestedUrls = new List<string>();
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requestedUrls.Add(request.RequestUri!.AbsoluteUri);
            if (request.RequestUri.Query.Contains("page=dapi", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var page = await provider.SearchAsync(
            new GallerySearchRequest("cat", Page: 2, PageSize: 50));

        Assert.Single(page.Posts);
        Assert.Contains(requestedUrls, url => url.Contains("pid=42", StringComparison.Ordinal));
        Assert.DoesNotContain(requestedUrls, url => url.Contains("pid=50", StringComparison.Ordinal));
        Assert.Equal(3, page.TotalPages);
    }

    [Fact]
    public async Task GelbooruHtmlFallback_ApproximatePageCountDoesNotHideFurtherResults()
    {
        var postsHtml = string.Concat(Enumerable.Range(1, 42).Select(id =>
            $"""<div class="thumbnail-preview"><a id="p{id}"><img src="//simg3.gelbooru.com/thumbnails/{id}.jpg" title="cat" /></a></div>"""));
        var html = postsHtml + """
        <div class="pagination">
          <a href="index.php?page=post&amp;pid=0">1</a>
          <a href="index.php?page=post&amp;pid=42">2</a>
          <a href="index.php?page=post&amp;pid=84">3</a>
        </div>
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.Query.Contains("page=dapi", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var page = await provider.SearchAsync(
            new GallerySearchRequest("cat", Page: 4, PageSize: 50));

        Assert.Equal(42, page.Posts.Count);
        Assert.Equal(3, page.TotalPages);
        Assert.False(page.IsTotalCountExact);
        Assert.True(page.HasMore);
    }

    [Fact]
    public async Task GelbooruProvider_RejectsHtmlReturnedForPreviewImage()
    {
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>Access denied</body></html>", Encoding.UTF8, "text/html")
        }));
        using var provider = new GelbooruGalleryProvider(client);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            provider.OpenReadAsync(new Uri("https://img.example.test/preview.jpg")));

        Assert.Contains("text/html", error.Message);
        Assert.Contains("hotlink challenge", error.Message);
    }

    [Fact]
    public async Task EHentaiProvider_ParsesGallerySearchResults()
    {
        const string html = """
        <table><tr><td><a href="/g/12345/abcdef1234/"><img src="https://ehgt.org/thumb.jpg" /></a></td>
        <td><div class="glink">Sample <b>Gallery</b></div><div>42 pages</div></td></tr></table>
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        }));
        using var provider = new EHentaiGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("sample", PageSize: 25));

        var gallery = Assert.Single(page.Posts);
        Assert.Equal("e-hentai", gallery.SourceId);
        Assert.Equal(12345, gallery.Id);
        Assert.Contains("/g/12345/abcdef1234/", gallery.FileUrl);
        Assert.Equal("Sample Gallery", gallery.Tags[0]);
    }

    [Fact]
    public async Task EHentaiProvider_DownloadsGalleryImagesIntoDedicatedFolder()
    {
        const string galleryHtml = """
        <div class="gdtm"><a href="/s/pageToken/123-0"><img src="https://ehgt.org/thumb.jpg" /></a></div>
        """;
        const string imageHtml = """
        <html><body><img id="img" src="https://images.example.test/original.jpg" /></body></html>
        """;
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "images.example.test")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xD9]) };
            if (uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(imageHtml, Encoding.UTF8, "text/html") };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(galleryHtml, Encoding.UTF8, "text/html") };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 123, "https://ehgt.org/thumb.jpg",
            "https://e-hentai.org/g/123/token/", ["Sample gallery"], null, null, null, "gallery", ".html");

        try
        {
            var path = await provider.DownloadAsync(post, directory);
            Assert.True(Directory.Exists(path));
            var image = Assert.Single(Directory.GetFiles(path));
            Assert.EndsWith("0001.jpg", image);
            Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, await File.ReadAllBytesAsync(image));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_CanRemoveSelectedAndClearPendingItems()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.json"));
            var posts = new[]
            {
                new GalleryPost("danbooru", 1, "https://example.test/1.jpg", "https://example.test/1.jpg", [], 10, 10, 10, "s", ".jpg"),
                new GalleryPost("danbooru", 2, "https://example.test/2.jpg", "https://example.test/2.jpg", [], 10, 10, 10, "s", ".jpg")
            };
            Assert.Equal(2, await queue.EnqueueAsync(posts, directory));
            Assert.Equal(1, await queue.RemoveAsync([("danbooru", 1L)]));
            Assert.Equal(2, Assert.Single(queue.Items).PostId);
            Assert.Equal(1, await queue.ClearAsync());
            Assert.Empty(queue.Items);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task E621Provider_MapsGroupedTagsAndNestedPreview()
    {
        const string json = """
        {"posts":[{"id":92,"rating":"s","file":{"url":"https://static1.e621.net/data/92.png","width":800,"height":600,"size":4567,"ext":"png"},"preview":{"url":"https://static1.e621.net/data/preview/92.jpg"},"tags":{"general":["cat"],"species":["wolf"],"artist":["artist_name"]}}]}
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));
        using var provider = new E621GalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("cat", PageSize: 10));

        var post = Assert.Single(page.Posts);
        Assert.Equal("e621", post.SourceId);
        Assert.Equal(92, post.Id);
        Assert.Contains("wolf", post.Tags);
        Assert.Equal("https://static1.e621.net/data/preview/92.jpg", post.PreviewUrl);
    }

    [Fact]
    public async Task E621Provider_ReturnsExactPostAndPageCounts()
    {
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/posts/count.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"counts":{"posts":1234}}""", Encoding.UTF8, "application/json")
                };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"posts":[{"id":92,"file":{"url":"https://static1.e621.net/data/92.png","ext":"png"},"tags":{"general":["cat"]}}]}""", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new E621GalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("cat", PageSize: 10));

        Assert.Equal(1234, page.TotalCount);
        Assert.Equal(124, page.TotalPages);
        Assert.True(page.IsTotalCountExact);
        Assert.Equal(1, page.Page);
    }

    [Fact]
    public async Task YandereProvider_MapsMoebooruPosts()
    {
        const string json = """
        [{"id":93,"file_url":"https://files.yande.re/image/93.jpg","preview_url":"https://files.yande.re/sample/93.jpg","tags":"landscape sky","width":1920,"height":1080,"file_size":4,"rating":"s","file_ext":"jpg"}]
        """;
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/post.json", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                }
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1, 2, 3, 4])
                }));
        using var provider = new YandereGalleryProvider(client);

        try
        {
            var page = await provider.SearchAsync(new GallerySearchRequest("landscape", PageSize: 10));

            var post = Assert.Single(page.Posts);
            Assert.Equal("yandere", post.SourceId);
            Assert.Equal(93, post.Id);
            Assert.Equal(new[] { "landscape", "sky" }, post.Tags);
            Assert.Equal(".jpg", post.FileExtension);

            var downloadedPath = await provider.DownloadAsync(post, directory);
            Assert.EndsWith("yandere_93.jpg", downloadedPath);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(downloadedPath));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DanbooruProvider_RejectsNonHttpsBaseUrl()
    {
        Assert.Throws<ArgumentException>(() => new DanbooruGalleryProvider(new HttpClient(), "http://example.test"));
    }

    [Fact]
    public async Task DownloadQueue_MigratesLegacyJsonQueueToSqlite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var legacyPath = Path.Combine(directory, "queue.json");
        var post = new GalleryPost("danbooru", 789, "https://example.test/p.jpg",
            "https://example.test/f.jpg", ["migration"], 100, 100, 2048, "s", ".jpg");
        var item = new GalleryDownloadQueueItem("danbooru", 789, post, directory,
            GalleryDownloadStatus.Pending, null, null, DateTimeOffset.UtcNow);

        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(legacyPath, System.Text.Json.JsonSerializer.Serialize(
                new[] { item }, new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
                }));

            var queue = new GalleryDownloadQueue(legacyPath);
            await queue.LoadAsync();

            var restored = Assert.Single(queue.Items);
            Assert.Equal(789, restored.PostId);
            Assert.Equal("migration", Assert.Single(restored.Post.Tags));
            Assert.True(File.Exists(legacyPath + ".migrated"));
            Assert.True(File.Exists(legacyPath + ".db"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_PersistsContentHashIndexAcrossRestarts()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var queuePath = Path.Combine(directory, "queue.json");
        var destination = Path.Combine(directory, "downloads");
        var firstPost = new GalleryPost("danbooru", 901, "https://example.test/901.jpg",
            "https://example.test/901.jpg", [], 10, 10, 3, "s", ".jpg");
        var secondPost = new GalleryPost("danbooru", 902, "https://example.test/902.jpg",
            "https://example.test/902.jpg", [], 10, 10, 3, "s", ".jpg");

        try
        {
            var firstQueue = new GalleryDownloadQueue(queuePath);
            await firstQueue.EnqueueAsync([firstPost], destination);
            await firstQueue.ProcessPendingAsync(new GalleryBrowserFakeProvider());
            var firstPath = Assert.Single(firstQueue.Items).DownloadedPath!;
            Assert.True(File.Exists(firstPath));

            var restoredQueue = new GalleryDownloadQueue(queuePath);
            await restoredQueue.LoadAsync();
            await restoredQueue.EnqueueAsync([secondPost], destination);
            await restoredQueue.ProcessPendingAsync(new GalleryBrowserFakeProvider());

            var secondItem = Assert.Single(restoredQueue.Items, x => x.PostId == secondPost.Id);
            var secondPath = Path.Combine(destination, "danbooru_902.jpg");
            Assert.Equal(secondPath, secondItem.DownloadedPath);
            Assert.True(File.Exists(secondPath));
            Assert.Contains($"Duplicate content of {Path.GetFileName(firstPath)}", secondItem.Error);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_RetriesTransientServerErrorsBeforeCompleting()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.json"));
            var post = new GalleryPost("gelbooru", 503, "https://example.test/preview.jpg",
                "https://example.test/image.jpg", [], 10, 10, 10, "s", ".jpg");
            var provider = new GalleryBrowserTransientProvider();
            await queue.EnqueueAsync([post], directory);

            await queue.ProcessPendingAsync(provider);

            Assert.Equal(3, provider.Attempts);
            Assert.Equal(GalleryDownloadStatus.Completed, Assert.Single(queue.Items).Status);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_DoesNotRetryPermanent404()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.json"));
            var post = new GalleryPost("gelbooru", 504, "https://example.test/preview.jpg",
                "https://example.test/recovering.jpg", [], 10, 10, 10, "s", ".jpg");
            var provider = new GalleryBrowserTemporaryNotFoundProvider(temporaryFailures: 2);
            await queue.EnqueueAsync([post], directory);

            await queue.ProcessPendingAsync(provider);

            Assert.Equal(1, provider.Attempts);
            Assert.Equal(GalleryDownloadStatus.Unavailable, Assert.Single(queue.Items).Status);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_MarksHttp404AsUnavailableInsteadOfRetryableFailure()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.json"));
            var missingPost = new GalleryPost("gelbooru", 404, "https://example.test/preview.jpg",
                "https://example.test/missing.jpg", [], 10, 10, 10, "s", ".jpg");
            var availablePost = new GalleryPost("gelbooru", 405, "https://example.test/preview.jpg",
                "https://example.test/available.jpg", [], 10, 10, 10, "s", ".jpg");
            await queue.EnqueueAsync([missingPost, availablePost], directory);

            await queue.ProcessPendingAsync(new GalleryBrowserNotFoundProvider());

            var items = queue.Items.ToDictionary(item => item.PostId);
            Assert.Equal(GalleryDownloadStatus.Unavailable, items[404].Status);
            Assert.Contains("HTTP 404", items[404].Error);
            Assert.Contains("missing.jpg", items[404].Error);
            Assert.Equal(GalleryDownloadStatus.Completed, items[405].Status);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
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

            var provider = new GalleryBrowserFakeProvider();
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

    [Fact]
    public async Task GelbooruProvider_PassesNegativeTagsToDapiSearch()
    {
        string? requestedQuery = null;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requestedQuery = Uri.UnescapeDataString(request.RequestUri!.Query);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"post":[]}""", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new GelbooruGalleryProvider(client);

        await provider.SearchAsync(new GallerySearchRequest("cat -watermark", PageSize: 10));

        Assert.Contains("tags=cat -watermark", requestedQuery);
    }

    [Fact]
    public async Task Rule34Provider_PassesNegativeTagsToAuthenticatedDapiSearch()
    {
        string? requestedQuery = null;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requestedQuery = Uri.UnescapeDataString(request.RequestUri!.Query);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"post":[]}""", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new Rule34GalleryProvider(client);
        provider.SetCredentials("test-api-key", "12345");

        await provider.SearchAsync(new GallerySearchRequest("cat -watermark", PageSize: 10));

        Assert.Contains("tags=cat -watermark", requestedQuery);
        Assert.Contains("api_key=test-api-key", requestedQuery);
    }

    [Fact]
    public async Task E621Provider_PassesNegativeTagsToSearchAndCountRequests()
    {
        var requestedQueries = new List<string>();
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requestedQueries.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
            var json = request.RequestUri!.AbsolutePath.EndsWith("/posts/count.json", StringComparison.Ordinal)
                ? """{"counts":{"posts":0}}"""
                : """{"posts":[]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new E621GalleryProvider(client);

        await provider.SearchAsync(new GallerySearchRequest("wolf -watermark", PageSize: 10));

        Assert.Contains(requestedQueries, query => query.Contains("tags=wolf -watermark", StringComparison.Ordinal));
    }

    [Fact]
    public async Task YandereProvider_PassesNegativeTagsToSearchRequest()
    {
        string? requestedQuery = null;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requestedQuery = Uri.UnescapeDataString(request.RequestUri!.Query);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new YandereGalleryProvider(client);

        await provider.SearchAsync(new GallerySearchRequest("landscape -watermark", PageSize: 10));

        Assert.Contains("tags=landscape -watermark", requestedQuery);
    }

    [Fact]
    public async Task EHentaiProvider_PassesNegativeTermsToGallerySearch()
    {
        string? requestedQuery = null;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            requestedQuery = Uri.UnescapeDataString(request.RequestUri!.Query);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body></body></html>", Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);

        await provider.SearchAsync(new GallerySearchRequest("landscape -watermark", PageSize: 10));

        Assert.Contains("f_search=landscape -watermark", requestedQuery);
    }


}
