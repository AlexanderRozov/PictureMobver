using PictureMobver.Infrastructure.Sources.EHentai;

namespace PictureMobver.Infrastructure.Tests;

public sealed class EHentaiHtmlParserTests
{
    private static readonly Uri Site = new("https://e-hentai.org/");

    [Fact]
    public void Search_fixture_extracts_gallery_metadata_thumbnail_and_cursor()
    {
        var html = ReadFixture("SearchListing.html");
        var posts = EHentaiHtmlParser.ParseSearchResults(
            "e-hentai", Site, html, value => Uri.TryCreate(Site, value, out var uri) ? uri : null);

        var post = Assert.Single(posts);
        Assert.Equal(12345L, post.Id);
        Assert.Equal("https://e-hentai.org/g/12345/abcde/", post.FileUrl);
        Assert.Equal("Fixture Gallery & Title", post.Tags[0]);
        Assert.Equal("https://thumbs.example.test/preview.jpg", post.PreviewUrl);
        Assert.Equal("https://e-hentai.org/?f_search=fixture&next=cursor-2",
            EHentaiHtmlParser.GetSearchNextUrl(Site, html));
        Assert.True(EHentaiHtmlParser.HasSearchNextPage(html));
    }

    [Fact]
    public void Gallery_fixture_extracts_expected_count_image_pages_and_next_page()
    {
        var html = ReadFixture("GalleryPage.html");
        Assert.Equal(1118, EHentaiHtmlParser.ParseExpectedImageCount(html));
        Assert.Equal(new[]
        {
            "https://e-hentai.org/s/token-a/12345-1",
            "https://e-hentai.org/s/token-b/12345-2",
            "https://e-hentai.org/s/token-c/12345-3"
        }, EHentaiHtmlParser.ExtractImagePageUrls(Site, html).ToArray());
        Assert.Equal("https://e-hentai.org/?p=1",
            EHentaiHtmlParser.GetNextGalleryPageUrl(Site, html, "https://e-hentai.org/g/12345/abcde/"));
    }

    [Fact]
    public void Image_fixture_prefers_original_and_extracts_lazy_and_open_graph_fallbacks()
    {
        var html = ReadFixture("ImagePage.html");
        var candidates = EHentaiHtmlParser.ExtractImageCandidates(html);
        Assert.Equal(new[]
        {
            "https://cdn.example.test/original.jpg",
            "https://cdn.example.test/large.jpg",
            "https://cdn.example.test/lazy.jpg",
            "https://cdn.example.test/fallback.jpg"
        }, candidates);
        Assert.Equal(new[]
        {
            new Uri("https://cdn.example.test/original.jpg"),
            new Uri("https://cdn.example.test/large.jpg"),
            new Uri("https://cdn.example.test/lazy.jpg"),
            new Uri("https://cdn.example.test/fallback.jpg")
        }, EHentaiHtmlParser.FilterImageCandidates(
            Site, "https://e-hentai.org/s/token/12345-1", candidates));
    }

    [Fact]
    public void Malformed_fixture_returns_empty_or_unknown_values_without_throwing()
    {
        var html = ReadFixture("Malformed.html");
        Assert.Null(EHentaiHtmlParser.ParseExpectedImageCount(html));
        Assert.Null(EHentaiHtmlParser.GetSearchNextUrl(Site, html));
        Assert.Null(EHentaiHtmlParser.GetNextGalleryPageUrl(Site, html));
        Assert.Empty(EHentaiHtmlParser.ExtractImagePageUrls(Site, html));
        Assert.Empty(EHentaiHtmlParser.ExtractImageCandidates(html));
        Assert.False(EHentaiHtmlParser.IsBandwidthLimitPage(html));
    }

    [Theory]
    [InlineData("<html>509 Bandwidth Limit Exceeded</html>")]
    [InlineData("<html>Exceeded your bandwidth</html>")]
    [InlineData("<html>Temporarily unavailable due to bandwidth</html>")]
    public void Bandwidth_limit_pages_are_recognized(string html) =>
        Assert.True(EHentaiHtmlParser.IsBandwidthLimitPage(html));

    [Fact]
    public void Site_page_resolution_rejects_external_hosts_and_non_https_urls()
    {
        Assert.Throws<InvalidDataException>(() =>
            EHentaiHtmlParser.ResolveSitePage(Site, "https://attacker.example/g/1/token/"));
        Assert.Throws<InvalidDataException>(() =>
            EHentaiHtmlParser.ResolveSitePage(Site, "http://e-hentai.org/g/1/token/"));
    }

    private static string ReadFixture(string fileName)
    {
        var assembly = typeof(EHentaiHtmlParserTests).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .Single(name => name.EndsWith("." + fileName, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Fixture resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    [Fact]
    public void Search_cursor_supports_reordered_anchor_attributes()
    {
        const string html = "<a href='/?next=cursor-2' class='pager' id='unext'>Next</a>";

        Assert.Equal("https://e-hentai.org/?next=cursor-2", EHentaiHtmlParser.GetSearchNextUrl(Site, html));
        Assert.True(EHentaiHtmlParser.HasSearchNextPage(html));
    }

}
