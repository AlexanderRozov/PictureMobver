using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Sources;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SkiaImagePreviewProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"PictureMobver-preview-{Guid.NewGuid():N}");

    [Fact]
    public async Task DecodesJpegIntoBoundedPreview()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "sample.jpg");

        using (var sourceBitmap = new SKBitmap(new SKImageInfo(640, 480, SKColorType.Rgba8888, SKAlphaType.Opaque)))
        {
            sourceBitmap.Erase(SKColors.CornflowerBlue);
            using var image = SKImage.FromBitmap(sourceBitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 90);
            File.WriteAllBytes(path, encoded.ToArray());
        }

        var info = new FileInfo(path);
        var asset = new ImageAsset(
            path,
            "local:test",
            info.Name,
            "image/jpeg",
            info.Length,
            info.LastWriteTimeUtc,
            path);

        var provider = new SkiaImagePreviewProvider(new LocalFolderImageSourceProvider());
        var preview = await provider.LoadAsync(asset, 160, 120);

        Assert.Equal(160, preview.Width);
        Assert.Equal(120, preview.Height);
        Assert.Equal(preview.Width * 4, preview.RowBytes);
        Assert.Equal(preview.RowBytes * preview.Height, preview.Pixels.Length);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
