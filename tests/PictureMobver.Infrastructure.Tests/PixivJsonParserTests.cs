using System.Text.Json;
using PictureMobver.Infrastructure.Sources.Pixiv;

namespace PictureMobver.Infrastructure.Tests;

public sealed class PixivJsonParserTests
{
    [Fact]
    public void Search_fixture_maps_illustration_metadata_and_original_candidate()
    {
        using var document = JsonDocument.Parse(ReadFixture());
        Assert.True(PixivJsonParser.TryMapPost(document.RootElement, out var post));

        Assert.Equal(98765L, post.Id);
        Assert.Equal("https://i.pximg.net/c/250x250_80_a2/img-master/img/2024/01/01/00/00/00/98765_p0_square1200.jpg",
            post.PreviewUrl);
        Assert.Equal("https://i.pximg.net/img-original/img/2024/01/01/00/00/00/98765_p0.jpg", post.FileUrl);
        Assert.Equal(new[] { "blue_hair", "smile" }, post.Tags);
        Assert.Equal(1200, post.Width);
        Assert.Equal(1200, post.Height);
        Assert.Equal(987654L, post.FileSize);
        Assert.Equal("ugoira", post.Rating);
    }

    [Fact]
    public void Preview_without_img_master_path_uses_first_original_page_candidate()
    {
        var original = PixivJsonParser.ConvertToOriginalCandidate(
            "https://i.pximg.net/custom/preview/illustration.jpg", 123456);
        Assert.Equal("https://i.pximg.net/img-original/123456_p0.jpg", original);
    }

    [Fact]
    public void Missing_id_or_preview_is_not_mapped()
    {
        using var document = JsonDocument.Parse("""{"id":123}""");
        Assert.False(PixivJsonParser.TryMapPost(document.RootElement, out _));
    }

    private static string ReadFixture()
    {
        var assembly = typeof(PixivJsonParserTests).Assembly;
        var name = assembly.GetManifestResourceNames()
            .Single(x => x.EndsWith(".PixivSearchResult.json", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
