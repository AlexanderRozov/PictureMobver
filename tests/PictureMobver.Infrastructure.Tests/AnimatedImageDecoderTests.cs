using PictureMobver.Infrastructure.Imaging;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class AnimatedImageDecoderTests
{
    [Fact]
    public void TryGetMetadata_ReturnsNullForStaticPng()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(2, 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var metadata = AnimatedImageDecoder.TryGetMetadata(png.ToArray());
        Assert.Null(metadata);
    }

    [Fact]
    public void TryGetMetadata_RejectsUnsupportedData()
    {
        Assert.Throws<InvalidDataException>(() =>
            AnimatedImageDecoder.TryGetMetadata([0x01, 0x02, 0x03, 0x04]));
    }

    [Fact]
    public void DecodeFrameToPng_RejectsOutOfRangeFrame()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(2, 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AnimatedImageDecoder.DecodeFrameToPng(png.ToArray(), 0));
    }
}
