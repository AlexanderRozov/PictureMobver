using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;
using System.Net;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

public sealed class EHentaiGalleryProviderTests
{
    [Fact]
    public async Task Search_follows_next_page_and_parses_gallery_link()
    {
        var requested = new List<string>();
        using var client = new HttpClient(new StubHandler(request =>
        {
            var url = request.RequestUri!;
            requested.Add(url.AbsoluteUri);
            var html = url.Query.Contains("page=2", StringComparison.Ordinal)
                ? "<table><tr><td><a href=\"/g/123/token/\"><div class=\"glink\">Fixture Gallery</div></a></td></tr></table>"
                : "<a id=\"unext\" href=\"/?page=2\">Next</a>";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("cats:0 fixture", Page: 2, PageSize: 20));

        var gallery = Assert.Single(page.Posts);
        Assert.Equal(123, gallery.Id);
        Assert.Equal("Fixture Gallery", gallery.Tags[0]);
        Assert.True(requested.Any(url => url.Contains("page=2", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Search_rejects_509_bandwidth_placeholder_page()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>509 Bandwidth Limit Exceeded</html>", Encoding.UTF8, "text/html")
        }));
        using var provider = new EHentaiGalleryProvider(client);

        var error = await Assert.ThrowsAsync<PictureMobver.Application.Gallery.GalleryHttpException>(
            () => provider.SearchAsync(new GallerySearchRequest("fixture", Page: 1)));

        Assert.Equal(509, (int)error.StatusCode!.Value);
    }

    [Fact]
    public void Archive_completion_handles_five_thousand_existing_images()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var destination = Path.Combine(root, "downloads");
        var gallery = Path.Combine(destination, "e-hentai_9001");
        Directory.CreateDirectory(gallery);
        Directory.CreateDirectory(destination);
        try
        {
            for (var index = 1; index <= 5_000; index++)
                File.WriteAllBytes(Path.Combine(gallery, $"{index:0000}.jpg"), [0xFF, 0xD8, 0xFF]);

            File.WriteAllText(Path.Combine(destination, "e-hentai_9001.manifest.json"),
                """{"completed":true,"expectedImages":5000,"processedImages":5000}""");

            using var client = new HttpClient(new StubHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.NotFound)));
            using var provider = new EHentaiGalleryProvider(client);
            var post = new GalleryPost("e-hentai", 9001, "https://e-hentai.org/g/9001/token/",
                "https://e-hentai.org/g/9001/token/", [], null, null, null, null, ".html");

            Assert.True(provider.IsArchiveDownloadComplete(post, destination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Archive_completion_rejects_a_gap_in_numbered_images()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var destination = Path.Combine(root, "downloads");
        var gallery = Path.Combine(destination, "e-hentai_9002");
        Directory.CreateDirectory(gallery);
        try
        {
            File.WriteAllBytes(Path.Combine(gallery, "0001.jpg"), [0xFF, 0xD8, 0xFF]);
            File.WriteAllBytes(Path.Combine(gallery, "0003.jpg"), [0xFF, 0xD8, 0xFF]);
            File.WriteAllText(Path.Combine(destination, "e-hentai_9002.manifest.json"),
                """{"completed":true,"expectedImages":2,"processedImages":2}""");

            using var client = new HttpClient(new StubHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.NotFound)));
            using var provider = new EHentaiGalleryProvider(client);
            var post = new GalleryPost("e-hentai", 9002, "https://e-hentai.org/g/9002/token/",
                "https://e-hentai.org/g/9002/token/", [], null, null, null, null, ".html");

            Assert.False(provider.IsArchiveDownloadComplete(post, destination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
