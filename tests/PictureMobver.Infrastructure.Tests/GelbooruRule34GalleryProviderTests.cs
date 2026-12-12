using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using PictureMobver.Infrastructure.Sources.EHentai;
using PictureMobver.Infrastructure.Sources.Yandere;
using PictureMobver.Infrastructure.Sources.Gelboru;
using PictureMobver.Infrastructure.Sources.Rule34;

using System.Net;
using System.Text;
using PictureMobver.Infrastructure.Sources.E621;
using PictureMobver.Infrastructure.Sources.Danboru;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GelbooruRule34GalleryProviderTests
{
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
}
