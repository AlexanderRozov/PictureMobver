using System.Text.Json;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests;

public sealed class DanbooruJsonParserTests
{
    private static readonly Uri BaseUri = new("https://danbooru.donmai.us/");

    [Fact]
    public void Original_post_fixture_maps_metadata_and_urls()
    {
        using var document = JsonDocument.Parse(ReadFixture("DanbooruPost.json"));
        var post = DanbooruJsonParser.ParsePost(document.RootElement, BaseUri);

        Assert.NotNull(post);
        Assert.Equal(7654321L, post.Id);
        Assert.Equal("https://cdn.donmai.us/original/12/34/1234567890abcdef.jpg", post.FileUrl);
        Assert.Equal("https://cdn.donmai.us/preview/12/34/1234567890abcdef.jpg", post.PreviewUrl);
        Assert.Equal(new[] { "blue_hair", "green_eyes" }, post.Tags);
        Assert.Equal(2560, post.Width);
        Assert.Equal(1440, post.Height);
        Assert.Equal(2048000L, post.FileSize);
        Assert.Equal("s", post.Rating);
        Assert.Equal(".jpg", post.FileExtension);
        Assert.False(post.IsSample);
    }

    [Fact]
    public void Missing_original_uses_preview_and_marks_post_as_sample()
    {
        using var document = JsonDocument.Parse(ReadFixture("DanbooruSampleOnly.json"));
        var post = DanbooruJsonParser.ParsePost(document.RootElement, BaseUri);

        Assert.NotNull(post);
        Assert.Equal(post.PreviewUrl, post.FileUrl);
        Assert.True(post.IsSample);
        Assert.Equal(post.PreviewUrl, post.SampleUrl);
        Assert.Equal(".webp", post.FileExtension);
    }

    [Fact]
    public void Missing_id_does_not_create_a_post()
    {
        using var document = JsonDocument.Parse("""{"file_url":"https://cdn.donmai.us/file.jpg"}""");
        Assert.Null(DanbooruJsonParser.ParsePost(document.RootElement, BaseUri));
    }
    
    private static string ReadFixture(string fileName)
    {
        var assembly = typeof(DanbooruJsonParserTests).Assembly;
        var name = assembly.GetManifestResourceNames()
            .Single(x => x.EndsWith("." + fileName, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
