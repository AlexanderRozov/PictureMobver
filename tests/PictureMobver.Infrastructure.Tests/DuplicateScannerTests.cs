using PictureMobver.Core.Duplicates;
using PictureMobver.Infrastructure.Duplicates;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class DuplicateScannerTests
{
    [Fact]
    public async Task ScanAsync_OverlappingRoots_DoesNotCountSamePathTwice()
    {
        var root = Path.Combine(Path.GetTempPath(), $"duplicate-scan-{Guid.NewGuid():N}");
        var nested = Path.Combine(root, "nested");
        Directory.CreateDirectory(nested);
        try
        {
            var bytes = CreatePng();
            await File.WriteAllBytesAsync(Path.Combine(root, "first.png"), bytes);
            await File.WriteAllBytesAsync(Path.Combine(nested, "copy.png"), bytes);

            var scanner = new DuplicateScanner();
            var result = await scanner.ScanAsync(new DuplicateScanOptions(
                [root, nested],
                Recursive: true,
                IncludeVisualDuplicates: true,
                MaxConcurrency: 2));

            Assert.Equal(2, result.Files.Count);
            var exactGroup = Assert.Single(result.ExactGroups);
            Assert.Equal(2, exactGroup.Files.Count);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.DarkRed };
            canvas.DrawCircle(16, 16, 10, paint);
            canvas.Flush();
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
