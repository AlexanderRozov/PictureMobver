using System.Text.Json;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources.Gelboru;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GelbooruResponseParserTests
{
    private static readonly Uri BaseUri = new("https://gelbooru.com/");

    [Fact]
    public void Html_search_fixture_maps_thumbnail_post_and_pagination_estimate()
    {
        var page = GelbooruResponseParser.ParseHtmlSearch(
            ReadFixture("HtmlSearch.html"), 1, 0, ResolveMedia, CreatePost);

        var post = Assert.Single(page.Posts);
        Assert.Equal(123L, post.Id);
        Assert.Equal("https://img.example.test/images/1/123.jpg", post.FileUrl);
        Assert.Equal("https://img.example.test/thumbnails/1/thumbnail_123.jpg", post.PreviewUrl);
        Assert.Equal(new[] { "blue_hair", "cat" }, post.Tags);
        Assert.True(page.HasMore);
        Assert.Equal(84L, page.TotalCount);
        Assert.False(page.IsTotalCountExact);
    }

    [Fact]
    public void Json_search_fixture_maps_post_and_count_metadata()
    {
        using var document = JsonDocument.Parse(ReadFixture("JsonSearch.json"));
        var page = GelbooruResponseParser.ParseJsonPosts(
            document.RootElement, 1, 20, ResolveMedia, CreatePost);

        var post = Assert.Single(page.Posts);
        Assert.Equal(321L, post.Id);
        Assert.Equal("https://img.example.test/images/321.jpg", post.FileUrl);
        Assert.Equal("https://img.example.test/samples/321.jpg", post.SampleUrl);
        Assert.Equal(500L, page.TotalCount);
        Assert.True(page.IsTotalCountExact);
        Assert.Equal(25, page.TotalPages);
    }

    [Fact]
    public void Xml_search_fixture_maps_post_and_count_metadata()
    {
        var page = GelbooruResponseParser.ParseXmlPosts(
            ReadFixture("XmlSearch.xml"), 2, 1, ResolveMedia, CreatePost);

        var post = Assert.Single(page.Posts);
        Assert.Equal(456L, post.Id);
        Assert.Equal("https://img.example.test/images/456.png", post.FileUrl);
        Assert.Equal("https://img.example.test/samples/456.jpg", post.SampleUrl);
        Assert.Equal(3L, page.TotalCount);
        Assert.True(page.IsTotalCountExact);
    }

    [Fact]
    public void Post_detail_fixture_extracts_alternative_original_urls_without_duplicates()
    {
        var post = new GalleryPost("gelbooru", 789, "https://img.example.test/preview.jpg",
            "https://img.example.test/indexed.jpg", [], null, null, null, null, ".jpg");
        var candidates = GelbooruResponseParser.ExtractOriginalMediaUrls(
            BaseUri, post, ReadFixture("PostDetail.html"));

        Assert.Equal(2, candidates.Count);
        Assert.Equal("https://img.example.test/images/original_789.jpg", candidates[0].AbsoluteUri);
        Assert.Equal(candidates.Count, candidates.Distinct().Count());
    }

    [Fact]
    public void Html_access_challenge_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() =>
            GelbooruResponseParser.ParseHtmlSearch(
                "<html><title>Just a moment</title>cf-chl-</html>", 1, 0, ResolveMedia, CreatePost));
    }

    private static Uri? ResolveMedia(string? value) =>
        Uri.TryCreate(BaseUri, value, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    private static GalleryPost? CreatePost(
        long? id, string? fileUrl, string? previewUrl, IReadOnlyList<string> tags,
        int? width, int? height, long? size, string? rating, string? extension)
    {
        var file = ResolveMedia(fileUrl);
        if (!id.HasValue || file is null) return null;
        var preview = ResolveMedia(previewUrl) ?? file;
        var ext = string.IsNullOrWhiteSpace(extension) ? Path.GetExtension(file.AbsolutePath) : extension;
        if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
        if (!ext.StartsWith('.')) ext = "." + ext;
        return new GalleryPost("gelbooru", id.Value, preview.AbsoluteUri, file.AbsoluteUri,
            tags, width, height, size, rating, ext);
    }

    private static string ReadFixture(string fileName)
    {
        var assembly = typeof(GelbooruResponseParserTests).Assembly;
        var name = assembly.GetManifestResourceNames()
            .Single(x => x.EndsWith("." + fileName, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
