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
