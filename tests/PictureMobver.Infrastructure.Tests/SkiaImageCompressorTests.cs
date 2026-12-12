using PictureMobver.Application.Compression;
using PictureMobver.Infrastructure.Compression;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SkiaImageCompressorTests
{
    [Fact]
    public async Task CompressAsync_SkipsFileAtExactThreshold_AndKeepsSourceUntouched()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var source = Path.Combine(root, "exact-threshold.jpg");
            var original = new byte[10];
            await File.WriteAllBytesAsync(source, original);

            var compressor = new SkiaImageCompressor();
            var result = await compressor.CompressAsync(
                source,
                Path.Combine(root, "output"),
                new CompressionOptions(MinimumFileSizeBytes: original.Length));

            Assert.Equal(CompressionStatus.SkippedBelowThreshold, result.Status);
            Assert.Equal(original, await File.ReadAllBytesAsync(source));
            Assert.False(Directory.Exists(Path.Combine(root, "output")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CompressAsync_CreatesSmallerCopy_WithoutChangingOriginal()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var source = Path.Combine(root, "source.jpg");
            CreateHighQualityJpeg(source);
            var originalBytes = await File.ReadAllBytesAsync(source);

            var compressor = new SkiaImageCompressor();
            var outputDirectory = Path.Combine(root, "compressed");
            var result = await compressor.CompressAsync(
                source,
                outputDirectory,
                new CompressionOptions(MinimumFileSizeBytes: 1, JpegQuality: 35));

            Assert.Equal(CompressionStatus.Compressed, result.Status);
            Assert.NotNull(result.OutputPath);
            Assert.True(File.Exists(result.OutputPath));
            Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(source));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CompressAsync_AppliesExifRotationToEncodedOutput()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var source = Path.Combine(root, "rotated-source.jpg");
            using (var bitmap = new SKBitmap(new SKImageInfo(160, 96, SKColorType.Bgra8888, SKAlphaType.Premul)))
            {
                using var canvas = new SKCanvas(bitmap);
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = SKColors.DarkBlue };
                canvas.DrawRect(new SKRect(8, 8, 72, 88), paint);
                canvas.Flush();
                using var image = SKImage.FromBitmap(bitmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 100);
                await File.WriteAllBytesAsync(source, AddExifOrientation(encoded.ToArray(), 6));
            }

            var compressor = new SkiaImageCompressor();
            var result = await compressor.CompressAsync(
                source,
                Path.Combine(root, "compressed"),
                new CompressionOptions(MinimumFileSizeBytes: 1, JpegQuality: 75));

            Assert.Equal(CompressionStatus.Compressed, result.Status);
            Assert.NotNull(result.OutputPath);
            using var output = SKBitmap.Decode(result.OutputPath);
            Assert.NotNull(output);
            Assert.Equal(96, output.Width);
            Assert.Equal(160, output.Height);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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

    private static void CreateHighQualityJpeg(string path)
    {
        const int size = 1024;
        using var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var random = new Random(42);

        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                bitmap.SetPixel(x, y, new SKColor(
                    (byte)random.Next(256),
                    (byte)random.Next(256),
                    (byte)random.Next(256)));

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 100);
        using var output = File.Create(path);
        encoded.SaveTo(output);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PictureMobver.CompressionTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
