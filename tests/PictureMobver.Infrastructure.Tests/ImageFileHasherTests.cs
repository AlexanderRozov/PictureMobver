using PictureMobver.Infrastructure.Duplicates;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ImageFileHasherTests
{
    [Fact]
    public async Task HashAsync_StaticImage_ProducesShaAndPerceptualHashes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"duplicate-hasher-{Guid.NewGuid():N}.png");
        try
        {
            using var bitmap = new SKBitmap(new SKImageInfo(64, 48, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = SKColors.DarkBlue };
                canvas.DrawRect(new SKRect(8, 8, 52, 40), paint);
                canvas.Flush();
            }

            using (var image = SKImage.FromBitmap(bitmap))
            using (var encoded = image.Encode(SKEncodedImageFormat.Png, 100))
                await File.WriteAllBytesAsync(path, encoded.ToArray());

            var result = await new ImageFileHasher().HashAsync(path);

            Assert.Equal(64, result.Sha256.Length);
            Assert.NotNull(result.PHash);
            Assert.NotNull(result.DHash);
            Assert.False(result.IsAnimated);
            Assert.Equal(64, result.Width);
            Assert.Equal(48, result.Height);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(SKEncodedOrigin.TopLeft, 2, 3, 0, 0)]
    [InlineData(SKEncodedOrigin.TopRight, 2, 3, 1, 0)]
    [InlineData(SKEncodedOrigin.BottomRight, 2, 3, 1, 2)]
    [InlineData(SKEncodedOrigin.BottomLeft, 2, 3, 0, 2)]
    [InlineData(SKEncodedOrigin.LeftTop, 3, 2, 0, 0)]
    [InlineData(SKEncodedOrigin.RightTop, 3, 2, 2, 0)]
    [InlineData(SKEncodedOrigin.RightBottom, 3, 2, 2, 1)]
    [InlineData(SKEncodedOrigin.LeftBottom, 3, 2, 0, 1)]
    public void ApplyOrientation_MapsTopLeftPixelAccordingToExif(
        SKEncodedOrigin origin, int expectedWidth, int expectedHeight, int expectedX, int expectedY)
    {
        using var source = new SKBitmap(new SKImageInfo(2, 3, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.Erase(SKColors.Black);
        source.SetPixel(0, 0, SKColors.Red);

        using var oriented = ImageFileHasher.ApplyOrientation(source, origin);

        Assert.Equal(expectedWidth, oriented.Width);
        Assert.Equal(expectedHeight, oriented.Height);
        Assert.Equal(SKColors.Red, oriented.GetPixel(expectedX, expectedY));
    }

    [Fact]
    public void ApplyOrientation_RightTop_RotatesClockwiseAndSwapsDimensions()
    {
        using var source = new SKBitmap(new SKImageInfo(2, 3, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.SetPixel(0, 0, SKColors.Red);
        source.SetPixel(1, 0, SKColors.Green);
        source.SetPixel(0, 1, SKColors.Blue);
        source.SetPixel(1, 1, SKColors.Yellow);
        source.SetPixel(0, 2, SKColors.Magenta);
        source.SetPixel(1, 2, SKColors.Cyan);

        using var oriented = ImageFileHasher.ApplyOrientation(source, SKEncodedOrigin.RightTop);

        Assert.Equal(3, oriented.Width);
        Assert.Equal(2, oriented.Height);
        Assert.Equal(SKColors.Magenta, oriented.GetPixel(0, 0));
        Assert.Equal(SKColors.Blue, oriented.GetPixel(1, 0));
        Assert.Equal(SKColors.Red, oriented.GetPixel(2, 0));
        Assert.Equal(SKColors.Cyan, oriented.GetPixel(0, 1));
        Assert.Equal(SKColors.Yellow, oriented.GetPixel(1, 1));
        Assert.Equal(SKColors.Green, oriented.GetPixel(2, 1));
    }
}
