using PictureMobver.Application.Imaging;
using PictureMobver.Infrastructure.Imaging;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SkiaImageFilePreviewDecoderTests
{
    [Fact]
    public async Task DecodesLargeStaticImageThroughSkiaWithoutAvaloniaDecoder()
    {
        var path = CreateImageFile(4000, 2000, SKEncodedImageFormat.Png);
        try
        {
            IImageFilePreviewDecoder decoder = new SkiaImageFilePreviewDecoder();

            var preview = await decoder.DecodeFileAsync(
                path, ImageDecodeLimits.MaximumImageDimension, ImageDecodeLimits.MaximumImageDimension);

            Assert.Equal(4000, preview.Width);
            Assert.Equal(2000, preview.Height);
            Assert.Equal(preview.Width * 4, preview.RowBytes);
            Assert.Equal(preview.RowBytes * preview.Height, preview.Pixels.Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DecodesEncodedWebpFrameDataThroughSkia()
    {
        var path = CreateImageFile(640, 360, SKEncodedImageFormat.Webp);
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            IImageFilePreviewDecoder decoder = new SkiaImageFilePreviewDecoder();

            var preview = await decoder.DecodeAsync(
                bytes, ImageDecodeLimits.MaximumImageDimension, ImageDecodeLimits.MaximumImageDimension);

            Assert.Equal(640, preview.Width);
            Assert.Equal(360, preview.Height);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RejectsImagesAboveGlobalDimensionLimitBeforeDecodingPixels()
    {
        var path = CreateImageFile(32, 16, SKEncodedImageFormat.Jpeg);
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            ReplaceJpegDimensions(bytes, ImageDecodeLimits.MaximumImageDimension + 1, 16);
            await File.WriteAllBytesAsync(path, bytes);

            var decoder = new SkiaImageFilePreviewDecoder();
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                decoder.DecodeFileAsync(
                    path, ImageDecodeLimits.MaximumImageDimension, ImageDecodeLimits.MaximumImageDimension));

            Assert.Contains("invalid dimensions", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string CreateImageFile(int width, int height, SKEncodedImageFormat format)
    {
        var path = Path.Combine(Path.GetTempPath(), $"picturemobver-preview-{Guid.NewGuid():N}.img");
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, 95);
        using var output = File.Create(path);
        encoded.SaveTo(output);
        return path;
    }

    private static void ReplaceJpegDimensions(byte[] jpeg, int width, int height)
    {
        for (var index = 2; index < jpeg.Length - 9; index++)
        {
            if (jpeg[index] != 0xFF || jpeg[index + 1] is not (0xC0 or 0xC2))
                continue;

            jpeg[index + 5] = (byte)(height >> 8);
            jpeg[index + 6] = (byte)height;
            jpeg[index + 7] = (byte)(width >> 8);
            jpeg[index + 8] = (byte)width;
            return;
        }

        throw new InvalidDataException("The generated JPEG has no supported frame header.");
    }
}
