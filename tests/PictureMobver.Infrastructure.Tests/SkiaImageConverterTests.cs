using PictureMobver.Application.Imaging;
using PictureMobver.Infrastructure.Imaging;
using SkiaSharp;
using System.Security.Cryptography;
using ImageConversionFormat = PictureMobver.Application.Imaging.ImageConversionFormat;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SkiaImageConverterTests
{
    [Theory]
    [InlineData(ImageConversionFormat.Png, SKEncodedImageFormat.Png)]
    [InlineData(ImageConversionFormat.Jpeg, SKEncodedImageFormat.Jpeg)]
    [InlineData(ImageConversionFormat.WebP, SKEncodedImageFormat.Webp)]
    public async Task ConvertsStillImageAndReturnsMatchingHash(
        ImageConversionFormat outputFormat,
        SKEncodedImageFormat expectedFormat)
    {
        var sourcePath = CreateTemporaryImage();
        try
        {
            IImageConverter converter = new SkiaImageConverter();

            var result = await converter.ConvertAsync(sourcePath, outputFormat);

            Assert.NotEmpty(result.Bytes);
            Assert.Equal(
                Convert.ToHexString(SHA256.HashData(result.Bytes)),
                result.Sha256);

            using var stream = new MemoryStream(result.Bytes, writable: false);
            using var codec = SKCodec.Create(stream);
            Assert.NotNull(codec);
            Assert.Equal(expectedFormat, codec.EncodedFormat);
            Assert.Equal(32, codec.Info.Width);
            Assert.Equal(16, codec.Info.Height);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    [Fact]
    public async Task AppliesExifOrientationBeforeEncoding()
    {
        var sourcePath = CreateTemporaryImage();
        try
        {
            var jpeg = await File.ReadAllBytesAsync(sourcePath);
            await File.WriteAllBytesAsync(sourcePath, AddExifOrientation(jpeg, 6));

            var result = await new SkiaImageConverter().ConvertAsync(
                sourcePath, ImageConversionFormat.Png);

            using var stream = new MemoryStream(result.Bytes, writable: false);
            using var codec = SKCodec.Create(stream);

            Assert.NotNull(codec);
            Assert.Equal(16, codec.Info.Width);
            Assert.Equal(32, codec.Info.Height);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    [Fact]
    public async Task RejectsImagesWhoseDecodedWorkingSetExceedsExportBudget()
    {
        var sourcePath = CreateTemporaryImage();
        try
        {
            // 6000 × 6000 × 4 = 144,000,000 bytes, above the 128 MiB export budget.
            var jpeg = await File.ReadAllBytesAsync(sourcePath);
            var oversized = ReplaceJpegDimensions(jpeg, 6000, 6000);
            await File.WriteAllBytesAsync(sourcePath, oversized);

            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => new SkiaImageConverter().ConvertAsync(sourcePath, ImageConversionFormat.Png));

            Assert.Contains("decoded export memory limit", error.Message);
        }
        finally
        {
            File.Delete(sourcePath);
        }
    }

    private static string CreateTemporaryImage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"picturemobver-convert-{Guid.NewGuid():N}.jpg");
        using var bitmap = new SKBitmap(new SKImageInfo(32, 16, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        using var output = File.Create(path);
        encoded.SaveTo(output);
        return path;
    }

    private static byte[] AddExifOrientation(byte[] jpeg, ushort orientation)
    {
        var payload = Convert.FromHexString("4578696600004D4D002A00000008000101120003000000010000000000000000");
        payload[24] = (byte)(orientation >> 8);
        payload[25] = (byte)orientation;
        var segmentLength = payload.Length + 2;
        var result = new byte[jpeg.Length + payload.Length + 4];
        result[0] = jpeg[0];
        result[1] = jpeg[1];
        result[2] = 0xFF;
        result[3] = 0xE1;
        result[4] = (byte)(segmentLength >> 8);
        result[5] = (byte)segmentLength;
        Buffer.BlockCopy(payload, 0, result, 6, payload.Length);
        Buffer.BlockCopy(jpeg, 2, result, 6 + payload.Length, jpeg.Length - 2);
        return result;
    }

    private static byte[] ReplaceJpegDimensions(byte[] jpeg, int width, int height)
    {
        var result = jpeg.ToArray();
        for (var i = 2; i < result.Length - 9; i++)
        {
            if (result[i] != 0xFF || result[i + 1] is not (0xC0 or 0xC2))
                continue;

            result[i + 5] = (byte)(height >> 8);
            result[i + 6] = (byte)height;
            result[i + 7] = (byte)(width >> 8);
            result[i + 8] = (byte)width;
            return result;
        }

        throw new InvalidDataException("The generated JPEG has no supported frame header.");
    }
}
