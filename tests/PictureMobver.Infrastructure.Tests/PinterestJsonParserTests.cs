using System.Text.Json;
using PictureMobver.Infrastructure.Sources.Pinterest;

namespace PictureMobver.Infrastructure.Tests;

public sealed class PinterestJsonParserTests
{
    [Fact]
    public void Pin_uses_largest_available_image_and_small_preview()
    {
        const string json = """
        {
          "id": "987654321",
          "title": "Reference",
          "description": "A sample pin",
          "link": "https://www.pinterest.com/pin/987654321/",
          "media": {
            "images": {
              "150x150": {
                "url": "https://i.pinimg.com/150x150/aa/bb/cc/small.jpg",
                "width": 150,
                "height": 150
              },
              "400x300": {
                "url": "https://i.pinimg.com/400x300/aa/bb/cc/medium.jpg",
                "width": 400,
                "height": 300
              },
              "originals": {
                "url": "https://i.pinimg.com/originals/aa/bb/cc/full.png",
                "width": 2400,
                "height": 3200
              }
            }
          }
        }
        """;

        using var document = JsonDocument.Parse(json);
        Assert.True(PinterestJsonParser.TryMapPin(document.RootElement, out var post));

        Assert.Equal("pinterest", post.SourceId);
        Assert.Equal(987654321L, post.Id);
        Assert.Equal("https://i.pinimg.com/400x300/aa/bb/cc/medium.jpg", post.PreviewUrl);
        Assert.Equal("https://i.pinimg.com/originals/aa/bb/cc/full.png", post.FileUrl);
        Assert.Equal(2400, post.Width);
        Assert.Equal(3200, post.Height);
        Assert.Equal(".png", post.FileExtension);
        Assert.Equal("https://www.pinterest.com/pin/987654321/", post.SourcePostUrl);
        Assert.Contains("A sample pin", post.SourceText);
    }

    [Fact]
    public void Video_pin_is_skipped_even_when_it_has_a_cover_image()
    {
        using var document = JsonDocument.Parse("""
        {"id":"123","media":{"media_type":"video","images":{"150x150":{"url":"https://i.pinimg.com/150x150/a/b/c.jpg","width":150,"height":150}}}}
        """);
        Assert.False(PinterestJsonParser.TryMapPin(document.RootElement, out _));
    }

    [Theory]
    [InlineData("""{"id":"not-a-number","media":{"images":{}}}""")]
    [InlineData("""{"id":"123","media":{"images":{}}}""")]
    [InlineData("""{"id":"123","media":{"images":{"large":{"url":"https://example.com/image.jpg","width":1200,"height":800}}}}""")]
    public void Invalid_or_non_pinterest_pin_is_skipped(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(PinterestJsonParser.TryMapPin(document.RootElement, out _));
    }
}
