using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources.EHentai;
using System.Net;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

public sealed class EHentaiGalleryProviderTests
{
    [Fact]
    public void Declares_its_resumable_single_image_and_archive_capabilities()
    {
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)));
        using var provider = new EHentaiGalleryProvider(client);

        Assert.True(provider.Capabilities.SupportsResumableDownloads);
        Assert.True(provider.Capabilities.SupportsSingleImageDownload);
        Assert.True(provider.Capabilities.SupportsArchiveCompletion);
    }

    [Fact]
    public async Task Search_follows_next_page_and_parses_gallery_link()
    {
        var requested = new List<string>();
        var requestsWithHeaders = 0;
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var url = request.RequestUri!;
            requested.Add(url.AbsoluteUri);
            if (request.Headers.Referrer?.AbsoluteUri == "https://e-hentai.org/" &&
                request.Headers.UserAgent.Any() &&
                request.Headers.Accept.Any(value => value.MediaType == "text/html"))
                requestsWithHeaders++;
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
        Assert.Equal(2, requestsWithHeaders);
    }

    [Fact]
    public async Task Search_concurrent_page_requests_reuse_cached_cursor_pages()
    {
        var requested = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            requested.Add(uri.AbsoluteUri);
            var pageNumber = uri.Query.Contains("next=cursor-2", StringComparison.Ordinal) ? 2
                : uri.Query.Contains("next=cursor-3", StringComparison.Ordinal) ? 3 : 1;
            var html = pageNumber switch
            {
                1 => "<table><tr><td><a href=\"/g/101/one/\"><div class=\"glink\">One</div></a></td></tr></table><a id=\"unext\" href=\"/?next=cursor-2\">Next</a>",
                2 => "<table><tr><td><a href=\"/g/102/two/\"><div class=\"glink\">Two</div></a></td></tr></table><a id=\"unext\" href=\"/?next=cursor-3\">Next</a>",
                _ => "<table><tr><td><a href=\"/g/103/three/\"><div class=\"glink\">Three</div></a></td></tr></table>"
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);

        var pages = await Task.WhenAll(
            provider.SearchAsync(new GallerySearchRequest("fixture", Page: 1, PageSize: 20)),
            provider.SearchAsync(new GallerySearchRequest("fixture", Page: 2, PageSize: 20)),
            provider.SearchAsync(new GallerySearchRequest("fixture", Page: 3, PageSize: 20)));

        Assert.Equal(101, Assert.Single(pages[0].Posts).Id);
        Assert.Equal(102, Assert.Single(pages[1].Posts).Id);
        Assert.Equal(103, Assert.Single(pages[2].Posts).Id);
        Assert.Equal(3, requested.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Search_rejects_509_bandwidth_placeholder_page()
    {
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>509 Bandwidth Limit Exceeded</html>", Encoding.UTF8, "text/html")
        }));
        using var provider = new EHentaiGalleryProvider(client);

        var error = await Assert.ThrowsAsync<GalleryHttpException>(
            () => provider.SearchAsync(new GallerySearchRequest("fixture", Page: 1)));

        Assert.Equal(509, (int)error.StatusCode!.Value);
    }

    [Fact]
    public async Task Search_does_not_use_gallery_html_url_as_thumbnail_when_preview_is_missing()
    {
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "<table><tr><td><a href=\"/g/4382802/e1d0c1e052/\"><div class=\"glink\">Fixture Gallery</div></a></td></tr></table>",
                Encoding.UTF8, "text/html")
        }));
        using var provider = new EHentaiGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("fixture", Page: 1));

        var gallery = Assert.Single(page.Posts);
        Assert.Equal(string.Empty, gallery.PreviewUrl);
        Assert.Equal("https://e-hentai.org/g/4382802/e1d0c1e052/", gallery.FileUrl);
    }

    [Theory]
    [InlineData("<div class='gpc'>Showing 1 - 20 of 2 pages</div>", 2)]
    [InlineData("<div class='gpc'>Showing 1 - 20 of 1,234 pages</div>", 1234)]
    public async Task Viewer_media_count_parses_gallery_pagination_summary(
        string countMarkup, int expectedCount)
    {
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    countMarkup + "<a href='/s/token/9004-1'>1</a><a id='unext' href='/?page=2'>Next</a>",
                    Encoding.UTF8, "text/html")
            }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 9004,
            "https://e-hentai.org/g/9004/token/",
            "https://e-hentai.org/g/9004/token/", [], null, null, null, null, ".html");

        var count = await provider.GetViewerMediaCountAsync(post);

        Assert.Equal(expectedCount, count);
    }

    [Theory]
    [InlineData("<table><tr><td class='gdt1'>Length:</td><td class='gdt2'>1,118 pages</td></tr></table>", 1118)]
    [InlineData("<p class='gpc'>Showing 1 - 400 of 1,118 images</p>", 1118)]
    [InlineData("<p class='gpc'>Showing 21 - 40 of 2,000 images</p>", 2000)]
    public async Task Viewer_media_count_parses_real_gallery_markup(
        string countMarkup, int expectedCount)
    {
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    countMarkup + "<a href='/s/token/9010-1'>1</a>",
                    Encoding.UTF8, "text/html")
            }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 9010,
            "https://e-hentai.org/g/9010/token/",
            "https://e-hentai.org/g/9010/token/", [], null, null, null, null, ".html");

        var count = await provider.GetViewerMediaCountAsync(post);

        Assert.Equal(expectedCount, count);
    }

    [Fact]
    public async Task Viewer_follows_gallery_thumbnail_pager_without_unext()
    {
        var requested = new List<string>();
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            requested.Add(uri.AbsoluteUri);
            if (uri.Host != "e-hentai.org")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0xFF, 0xD8, 0xFF])
                    { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }
                };
            }

            if (uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<html><img id='img' src='https://cdn.example.test/page-2.jpg'></html>",
                        Encoding.UTF8, "text/html")
                };
            }

            var html = uri.Query.Contains("p=1", StringComparison.Ordinal)
                ? "<p class='gpc'>Showing 21 - 40 of 2,000 images</p><a href='/s/token2/9011-2'>2</a>"
                : "<p class='gpc'>Showing 1 - 20 of 2,000 images</p>" +
                  "<a href='/s/token1/9011-1'>1</a>" +
                  "<table class='ptt'><tbody><tr><td class='ptds'><a href='https://e-hentai.org/g/9011/token/'>1</a></td>" +
                  "<td><a href='https://e-hentai.org/g/9011/token/?p=1'>&gt;</a></td></tr></tbody></table>";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 9011,
            "https://e-hentai.org/g/9011/token/",
            "https://e-hentai.org/g/9011/token/", [], null, null, null, null, ".html");

        var count = await provider.GetViewerMediaCountAsync(post);
        await using var image = await provider.OpenViewerReadAsync(post, 1);

        Assert.Equal(2000, count);
        Assert.Contains("https://e-hentai.org/g/9011/token/?p=1", requested);
        Assert.Contains("https://e-hentai.org/s/token2/9011-2", requested);
        Assert.Equal(3, await image.ReadAsync(new byte[3]));
    }

    [Fact]
    public async Task Viewer_generic_open_read_routes_gallery_url_through_image_page_resolver()
    {
        var requested = new List<string>();
        var galleryUrl = "https://e-hentai.org/g/3852941/d37144fb96/";
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            requested.Add(uri.AbsoluteUri);
            if (uri.Host == "e-hentai.org")
            {
                var html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                    ? "<html><img id='img' src='https://cdn.example.test/3852941-1.jpg'></html>"
                    : "<div>1 pages</div><a href='/s/5e05f3fdbe/3852941-1'>1</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0x01])
                { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);

        await using var image = await provider.OpenReadAsync(new Uri(galleryUrl));

        Assert.Contains(galleryUrl, requested);
        Assert.Contains("https://e-hentai.org/s/5e05f3fdbe/3852941-1", requested);
        Assert.Contains("https://cdn.example.test/3852941-1.jpg", requested);
        var bytes = new byte[4];
        Assert.Equal(4, await image.ReadAsync(bytes));
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0x01 }, bytes);
    }

    [Fact]
    public async Task Archive_download_supports_single_quoted_image_links_and_saves_every_page()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var requested = new List<string>();
        Directory.CreateDirectory(root);
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            requested.Add(uri.AbsoluteUri);
            if (uri.Host == "e-hentai.org")
            {
                var html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                    ? "<html><img id='img' src='https://cdn.example.test/image.jpg'></html>"
                    : uri.Query.Contains("page=2", StringComparison.Ordinal)
                        ? "<a href='/s/token2/3852941-2'>2</a>"
                        : "<div>2 pages</div><a href='/s/token1/3852941-1'>1</a><a href='/?page=2' id='unext'>Next</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0x02])
                { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 3852941,
            "https://e-hentai.org/g/3852941/d37144fb96/",
            "https://e-hentai.org/g/3852941/d37144fb96/", [],
            null, null, null, "gallery", ".html");

        try
        {
            var directory = await provider.DownloadWithProgressAsync(post, root, null);

            Assert.True(File.Exists(Path.Combine(directory, "0001.jpg")));
            Assert.True(File.Exists(Path.Combine(directory, "0002.jpg")));
            Assert.Contains("https://e-hentai.org/s/token1/3852941-1", requested);
            Assert.Contains("https://e-hentai.org/s/token2/3852941-2", requested);
            var manifest = await File.ReadAllTextAsync(Path.Combine(root, "e-hentai_3852941.manifest.json"));
            Assert.Contains("\"completed\": true", manifest);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Viewer_stops_when_gallery_pagination_repeats_a_page_instead_of_hanging()
    {
        var requestedPages = new List<string>();
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            requestedPages.Add(uri.AbsoluteUri);
            if (uri.Host != "e-hentai.org")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0xFF, 0xD8, 0xFF])
                };

            var html = uri.Query.Contains("page=2", StringComparison.Ordinal)
                ? "<a href='/s/token2/9003-2'>2</a><a id='unext' href='/?page=2'>Next</a>"
                : "<div>3 pages</div><a href='/s/token1/9003-1'>1</a><a id='unext' href='/?page=2'>Next</a>";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 9003, "https://e-hentai.org/g/9003/token/",
            "https://e-hentai.org/g/9003/token/", [], null, null, null, null, ".html");

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => provider.OpenViewerReadAsync(post, 2));

        Assert.Contains("repeated page URL", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, requestedPages.Count(url => url.Contains("page=2", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Viewer_resolves_lazy_loaded_external_image_instead_of_page_url_in_src()
    {
        var requestedImageHost = string.Empty;
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "e-hentai.org")
            {
                var html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                    ? "<html><img src=\"/s/token/1-1\" id=\"img\" data-src=\"//images.example.test/full/image.jpg\"></html>"
                    : "<div>1 pages</div><a href=\"/s/token/1-1\">1</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            requestedImageHost = uri.Host;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF])
                { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);

        await using var image = await provider.OpenViewerReadAsync(
            new GalleryPost("e-hentai", 77, "https://e-hentai.org/g/77/token/",
                "https://e-hentai.org/g/77/token/", [], null, null, null, null, ".html"));

        Assert.Equal("images.example.test", requestedImageHost);
        var bytes = new byte[3];
        Assert.Equal(3, await image.ReadAsync(bytes));
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, bytes);
    }

    [Fact]
    public async Task Viewer_prefers_original_src_over_lazy_data_src()
    {
        var requestedImageHost = string.Empty;
        string? imageReferer = null;
        string? imageAccept = null;
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "e-hentai.org")
            {
                var html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                    ? "<html><img id=\"img\" src=\"https://cdn.example.test/original.jpg\" data-src=\"https://e-hentai.org/placeholder.jpg\"></html>"
                    : "<div>1 pages</div><a href=\"/s/token/1-1\">1</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            requestedImageHost = uri.Host;
            imageReferer = request.Headers.Referrer?.AbsoluteUri;
            imageAccept = string.Join(",", request.Headers.Accept.Select(value => value.MediaType));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF])
                { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);

        await using var image = await provider.OpenViewerReadAsync(
            new GalleryPost("e-hentai", 79, "https://e-hentai.org/g/79/token/",
                "https://e-hentai.org/g/79/token/", [], null, null, null, null, ".html"));

        Assert.Equal("cdn.example.test", requestedImageHost);
        Assert.Equal("https://e-hentai.org/s/token/1-1", imageReferer);
        Assert.Contains("image/*", imageAccept);
        Assert.DoesNotContain("text/html", imageAccept);
        Assert.True(image.CanRead);
    }

    [Fact]
    public async Task Viewer_resolves_src_when_img_id_appears_after_src()
    {
        var requestedImageHost = string.Empty;
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "e-hentai.org")
            {
                var html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                    ? "<html><img src=\"https://cdn.example.test/full/image.webp\" class=\"fit\" id=\"img\"></html>"
                    : "<div>1 pages</div><a href=\"/s/token/1-1\">1</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            requestedImageHost = uri.Host;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0x52, 0x49, 0x46])
                { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/webp") } }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);

        await using var image = await provider.OpenViewerReadAsync(
            new GalleryPost("e-hentai", 78, "https://e-hentai.org/g/78/token/",
                "https://e-hentai.org/g/78/token/", [], null, null, null, null, ".html"));

        Assert.Equal("cdn.example.test", requestedImageHost);
        Assert.True(image.CanRead);
    }

    [Fact]
    public async Task Viewer_retries_gallery_initialization_after_malformed_page_response()
    {
        var galleryAttempts = 0;
        var requestedImageHost = string.Empty;
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "e-hentai.org")
            {
                if (uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            "<html><img id='img' src='https://cdn.example.test/page-1.jpg'></html>",
                            Encoding.UTF8,
                            "text/html")
                    };
                }

                galleryAttempts++;
                var html = galleryAttempts == 1
                    ? "<div>1 pages</div><a href='https://unexpected.example.test/s/token/9006-1'>1</a>"
                    : "<div>1 pages</div><a href='/s/token/9006-1'>1</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            requestedImageHost = uri.Host;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF])
                {
                    Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") }
                }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 9006,
            "https://e-hentai.org/g/9006/token/",
            "https://e-hentai.org/g/9006/token/", [], null, null, null, null, ".html");

        await Assert.ThrowsAsync<InvalidDataException>(
            () => provider.OpenViewerReadAsync(post, 0));

        await using var image = await provider.OpenViewerReadAsync(post, 0);

        Assert.Equal(2, galleryAttempts);
        Assert.Equal("cdn.example.test", requestedImageHost);
        Assert.True(image.CanRead);
    }

    [Fact]
    public async Task Viewer_retries_gallery_page_after_transient_http_failure()
    {
        var pageTwoAttempts = 0;
        var requestedImageHost = string.Empty;
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "e-hentai.org")
            {
                if (uri.Query.Contains("page=2", StringComparison.Ordinal))
                {
                    pageTwoAttempts++;
                    if (pageTwoAttempts == 1)
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            "<a href='/s/token2/9005-2'>2</a>",
                            Encoding.UTF8,
                            "text/html")
                    };
                }

                if (uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            "<html><img id='img' src='https://cdn.example.test/page-2.jpg'></html>",
                            Encoding.UTF8,
                            "text/html")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<div>2 pages</div><a href='/s/token1/9005-1'>1</a><a id='unext' href='/?page=2'>Next</a>",
                        Encoding.UTF8,
                        "text/html")
                };
            }

            requestedImageHost = uri.Host;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF])
                {
                    Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") }
                }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 9005,
            "https://e-hentai.org/g/9005/token/",
            "https://e-hentai.org/g/9005/token/", [], null, null, null, null, ".html");

        await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.OpenViewerReadAsync(post, 1));

        await using var image = await provider.OpenViewerReadAsync(post, 1);

        Assert.Equal(2, pageTwoAttempts);
        Assert.Equal("cdn.example.test", requestedImageHost);
        Assert.True(image.CanRead);
    }

    [Fact]
    public async Task Viewer_matches_rust_gallery_flow_with_single_quoted_links_and_reordered_pagination_attributes()
    {
        var requested = new List<string>();
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            requested.Add(uri.AbsoluteUri);
            if (uri.Host == "e-hentai.org")
            {
                var html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                    ? "<html><img src='https://cdn.example.test/original/page-2.jpg' id='img'></html>"
                    : uri.Query.Contains("page=2", StringComparison.Ordinal)
                        ? "<a href='/s/771b194bc5/4386658-2'>2</a>"
                        : "<div>2 pages</div><a href='/s/771b194bc5/4386658-1'>1</a><a href='/?page=2' id='unext'>Next</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF])
                { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 4386658, "https://e-hentai.org/g/4386658/534aeb5269/",
            "https://e-hentai.org/g/4386658/534aeb5269/", [], null, null, null, null, ".html");

        await using var image = await provider.OpenViewerReadAsync(post, 1);

        Assert.Contains("https://e-hentai.org/g/4386658/534aeb5269/", requested);
        Assert.Contains("https://e-hentai.org/?page=2", requested);
        Assert.Contains("https://e-hentai.org/s/771b194bc5/4386658-2", requested);
        Assert.Contains("https://cdn.example.test/original/page-2.jpg", requested);
        var bytes = new byte[3];
        Assert.Equal(3, await image.ReadAsync(bytes));
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, bytes);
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

            using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ =>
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

            using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ =>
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

    [Fact]
    public async Task Viewer_methods_are_reachable_through_the_provider_interface()
    {
        // IGallerySourceProvider inherits the required viewer contract. Keep the reference typed
        // to the abstraction so this test exercises the same dispatch path as the viewer window.
        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "<td class='gdt2'>3 pages</td><a href='/s/a/1-1'>1</a><a href='/s/b/1-2'>2</a><a href='/s/c/1-3'>3</a>",
                    Encoding.UTF8, "text/html")
            }));
        using var concrete = new EHentaiGalleryProvider(client);
        IGallerySourceProvider provider = concrete;
        var post = new GalleryPost("e-hentai", 1,
            "https://e-hentai.org/g/1/token/",
            "https://e-hentai.org/g/1/token/", [], null, null, null, null, ".html");

        Assert.Equal(3, await provider.GetViewerMediaCountAsync(post));
    }

    [Fact]
    public void Every_provider_declaring_viewer_members_maps_them_into_the_interface()
    {
        var types = typeof(EHentaiGalleryProvider).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } &&
                           typeof(IGallerySourceProvider).IsAssignableFrom(type));
        foreach (var type in types)
        {
            Assert.True(typeof(IViewerMediaProvider).IsAssignableFrom(type),
                $"{type.Name} must implement the required viewer-media contract.");
            var map = type.GetInterfaceMap(typeof(IViewerMediaProvider));
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                var name = map.InterfaceMethods[i].Name;
                if (name is not ("GetViewerMediaCountAsync" or "OpenViewerReadAsync")) continue;
                var parameters = map.InterfaceMethods[i].GetParameters().Select(p => p.ParameterType).ToArray();
                var declared = type.GetMethod(name,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.DeclaredOnly, null, parameters, null);
                if (declared is null) continue;
                Assert.True(map.TargetMethods[i] is not null && map.TargetMethods[i].DeclaringType == type,
                    $"{type.Name}.{name} is declared but not mapped to IViewerMediaProvider.");
            }
        }
    }
    [Fact]
    public void Archive_completion_rejects_non_image_payloads_with_image_extensions()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var destination = Path.Combine(root, "downloads");
        var gallery = Path.Combine(destination, "e-hentai_9100");
        Directory.CreateDirectory(gallery);
        try
        {
            File.WriteAllText(Path.Combine(gallery, "0001.jpg"), "<html>access denied</html>");
            File.WriteAllText(Path.Combine(destination, "e-hentai_9100.manifest.json"),
                """{"completed":true,"expectedImages":1,"processedImages":1}""");

            using var client = new HttpClient(new EHentaiTestHttpMessageHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.NotFound)));
            using var provider = new EHentaiGalleryProvider(client);
            var post = new GalleryPost("e-hentai", 9100, "https://e-hentai.org/g/9100/token/",
                "https://e-hentai.org/g/9100/token/", [], null, null, null, null, ".html");

            Assert.False(provider.IsArchiveDownloadComplete(post, destination));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Archive_download_redownloads_corrupt_existing_image_instead_of_skipping_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var galleryDirectory = Path.Combine(root, "e-hentai_9101");
        Directory.CreateDirectory(galleryDirectory);
        var corruptPath = Path.Combine(galleryDirectory, "0001.jpg");
        await File.WriteAllTextAsync(corruptPath, "<html>temporary access page</html>");

        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "e-hentai.org")
            {
                var html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                    ? "<html><img id='img' src='https://cdn.example.test/image.jpg'></html>"
                    : "<div>1 pages</div><a href='/s/token/9101-1'>1</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xD9])
                { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 9101, "https://e-hentai.org/g/9101/token/",
            "https://e-hentai.org/g/9101/token/", [], null, null, null, null, ".html");

        try
        {
            var resultDirectory = await provider.DownloadWithProgressAsync(post, root, null);
            var bytes = await File.ReadAllBytesAsync(Path.Combine(resultDirectory, "0001.jpg"));

            Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, bytes);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Single_image_download_replaces_corrupt_existing_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var existingPath = Path.Combine(root, "e-hentai_9102.jpg");
        await File.WriteAllTextAsync(existingPath, "<html>not an image</html>");

        using var client = new HttpClient(new EHentaiTestHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "e-hentai.org")
            {
                var html = uri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal)
                    ? "<html><img id='img' src='https://cdn.example.test/image.jpg'></html>"
                    : "<div>1 pages</div><a href='/s/token/9102-1'>1</a>";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xD9])
                { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg") } }
            };
        }));
        using var provider = new EHentaiGalleryProvider(client);
        var post = new GalleryPost("e-hentai", 9102, "https://e-hentai.org/g/9102/token/",
            "https://e-hentai.org/g/9102/token/", [], null, null, null, null, ".html");

        try
        {
            var result = await provider.DownloadSingleImageAsync(post, root);
            Assert.Equal(existingPath, result);
            Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, await File.ReadAllBytesAsync(result));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

}
