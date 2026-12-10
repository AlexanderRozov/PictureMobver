using PictureMobver.Infrastructure.Imaging;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SkiaImageOrientationTests
{
    [Theory]
    [InlineData(SKEncodedOrigin.TopLeft, 3, 2)]
    [InlineData(SKEncodedOrigin.TopRight, 3, 2)]
    [InlineData(SKEncodedOrigin.BottomRight, 3, 2)]
    [InlineData(SKEncodedOrigin.BottomLeft, 3, 2)]
    [InlineData(SKEncodedOrigin.LeftTop, 2, 3)]
    [InlineData(SKEncodedOrigin.RightTop, 2, 3)]
    [InlineData(SKEncodedOrigin.RightBottom, 2, 3)]
    [InlineData(SKEncodedOrigin.LeftBottom, 2, 3)]
    public void Apply_MapsEveryPixelForAllExifOrientations(
        SKEncodedOrigin origin,
        int expectedWidth,
        int expectedHeight)
    {
        using var source = CreateSource();
        using var result = SkiaImageOrientation.Apply(source, origin);

        Assert.Equal(expectedWidth, result.Width);
        Assert.Equal(expectedHeight, result.Height);

        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                var (targetX, targetY) = MapCoordinate(origin, x, y, source.Width, source.Height);
                Assert.Equal(source.GetPixel(x, y), result.GetPixel(targetX, targetY));
            }
        }
    }

    [Fact]
    public void Apply_PreservesSemiTransparentPixels()
    {
        using var source = new SKBitmap(new SKImageInfo(
            2, 1, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.SetPixel(0, 0, new SKColor(200, 100, 50, 128));
        source.SetPixel(1, 0, new SKColor(20, 80, 160, 64));

        using var result = SkiaImageOrientation.Apply(source, SKEncodedOrigin.TopRight);

        Assert.Equal(SKAlphaType.Premul, result.Info.AlphaType);
        Assert.Equal(source.GetPixel(0, 0), result.GetPixel(1, 0));
        Assert.Equal(source.GetPixel(1, 0), result.GetPixel(0, 0));
    }

    private static SKBitmap CreateSource()
    {
        var bitmap = new SKBitmap(new SKImageInfo(
            3, 2, SKColorType.Bgra8888, SKAlphaType.Premul));

        bitmap.SetPixel(0, 0, SKColors.Red);
        bitmap.SetPixel(1, 0, SKColors.Green);
        bitmap.SetPixel(2, 0, SKColors.Blue);
        bitmap.SetPixel(0, 1, SKColors.Yellow);
        bitmap.SetPixel(1, 1, SKColors.Magenta);
        bitmap.SetPixel(2, 1, SKColors.Cyan);
        return bitmap;
    }

    private static (int X, int Y) MapCoordinate(
        SKEncodedOrigin origin,
        int x,
        int y,
        int width,
        int height) =>
        origin switch
        {
            SKEncodedOrigin.TopLeft => (x, y),
            SKEncodedOrigin.TopRight => (width - 1 - x, y),
            SKEncodedOrigin.BottomRight => (width - 1 - x, height - 1 - y),
            SKEncodedOrigin.BottomLeft => (x, height - 1 - y),
            SKEncodedOrigin.LeftTop => (y, x),
            SKEncodedOrigin.RightTop => (height - 1 - y, x),
            SKEncodedOrigin.RightBottom => (height - 1 - y, width - 1 - x),
            SKEncodedOrigin.LeftBottom => (y, width - 1 - x),
            _ => (x, y)
        };
}
