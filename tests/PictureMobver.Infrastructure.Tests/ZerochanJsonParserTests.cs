using System.Text.Json;
using PictureMobver.Infrastructure.Sources.Zerochan;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ZerochanJsonParserTests
{
    [Fact]
    public void Search_fixture_maps_full_and_preview_urls_and_mixed_tag_shapes()
    {
        using var document = JsonDocument.Parse(ReadFixture());
        var item = Assert.Single(ZerochanJsonParser.FindItems(document.RootElement));

        Assert.True(ZerochanJsonParser.TryMapPost(item, out var post));
        Assert.Equal(98765L, post.Id);
        Assert.Equal("https://static.zerochan.net/sample.full.98765.jpg", post.FileUrl);
        Assert.Equal("https://static.zerochan.net/sample.600.98765.jpg", post.PreviewUrl);
        Assert.Equal(new[] { "anime", "blue_hair", "portrait" }, post.Tags);
        Assert.Equal(1920, post.Width);
        Assert.Equal(1080, post.Height);
        Assert.Equal(456789L, post.FileSize);
        Assert.Equal("safe", post.Rating);
        Assert.Equal(".jpg", post.FileExtension);
    }

    [Fact]
    public void Missing_id_or_media_url_is_not_mapped()
    {
        using var document = JsonDocument.Parse("""{"url":"https://static.zerochan.net/preview.jpg"}""");
        Assert.False(ZerochanJsonParser.TryMapPost(document.RootElement, out _));
    }

    [Fact]
    public void Unrecognized_root_shape_is_rejected()
    {
        using var document = JsonDocument.Parse("""{"results":[]}""");
        Assert.Throws<InvalidDataException>(() =>
            ZerochanJsonParser.FindItems(document.RootElement).ToArray());
    }

    private static string ReadFixture()
    {
        var assembly = typeof(ZerochanJsonParserTests).Assembly;
        var name = assembly.GetManifestResourceNames()
            .Single(x => x.EndsWith(".ZerochanSearch.json", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
