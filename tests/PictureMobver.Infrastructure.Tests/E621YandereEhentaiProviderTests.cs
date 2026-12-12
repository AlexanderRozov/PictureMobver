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

public sealed class E621YandereEhentaiProviderTests
{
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
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) };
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
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(image));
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
