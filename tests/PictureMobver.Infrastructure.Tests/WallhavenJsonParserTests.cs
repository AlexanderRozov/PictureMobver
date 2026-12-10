using System.Text.Json;
using PictureMobver.Infrastructure.Sources.WallHeaven;

namespace PictureMobver.Infrastructure.Tests;

public sealed class WallhavenJsonParserTests
{
    [Fact]
    public void Search_result_fixture_maps_post_fields()
    {
        using var document = JsonDocument.Parse(ReadFixture());
        var parsed = WallhavenJsonParser.TryParsePost(document.RootElement, out var post);

        Assert.True(parsed);
        Assert.True(post.Id > 0);
        Assert.Equal("https://w.wallhaven.cc/full/abc123/wallhaven-abc123.jpg", post.FileUrl);
        Assert.Equal("https://th.wallhaven.cc/small/abc123.jpg", post.PreviewUrl);
        Assert.Equal(3840, post.Width);
        Assert.Equal(2160, post.Height);
        Assert.Equal(1048576L, post.FileSize);
        Assert.Equal("sfw", post.Rating);
        Assert.Equal(".jpg", post.FileExtension);
        Assert.Equal(new[] { "landscape", "mountain" }, post.Tags);
    }

    [Theory]
    [InlineData("{\"id\":\"abc123\",\"path\":\"https://attacker.example/file.jpg\",\"thumbs\":{\"small\":\"https://th.wallhaven.cc/small/a.jpg\"}}")]
    [InlineData("{\"id\":\"invalid-id!\",\"path\":\"https://w.wallhaven.cc/file.jpg\",\"thumbs\":{\"small\":\"https://th.wallhaven.cc/small/a.jpg\"}}")]
    public void Invalid_ids_and_untrusted_media_hosts_are_rejected(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(WallhavenJsonParser.TryParsePost(document.RootElement, out _));
    }

    private static string ReadFixture()
    {
        var assembly = typeof(WallhavenJsonParserTests).Assembly;
        var name = assembly.GetManifestResourceNames()
            .Single(x => x.EndsWith(".WallhavenSearchResult.json", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
