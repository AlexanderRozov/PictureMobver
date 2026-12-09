using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Imaging;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SkiaImagePreviewProviderTests
{
    [Fact]
    public async Task DecodesTransparentPngToPremultipliedBgra()
    {
        var bytes = CreatePng(SKAlphaType.Unpremul, SKColors.Transparent, new SKColor(200, 100, 50, 128));
        var provider = new SkiaImagePreviewProvider(new SkiaPreviewMemoryImageSource(bytes));
        var preview = await provider.LoadAsync(CreateAsset("transparent.png"), 2560, 1600);

        Assert.Equal(2, preview.Width);
        Assert.Equal(1, preview.Height);
        Assert.Equal(preview.Width * 4, preview.RowBytes);

        // BGRA byte order and premultiplied alpha: every color component must be <= A.
        var pixel = preview.Pixels.AsSpan(4, 4);
        Assert.InRange(pixel[0], (byte)0, pixel[3]);
        Assert.InRange(pixel[1], (byte)0, pixel[3]);
        Assert.InRange(pixel[2], (byte)0, pixel[3]);
        Assert.Equal((byte)128, pixel[3]);
        Assert.Equal((byte)0, preview.Pixels[3]);
    }

    [Fact]
    public async Task DownscalesLargeImageWithoutExceedingRequestedBounds()
    {
        var bytes = CreatePng(SKAlphaType.Opaque, SKColors.White, SKColors.Black, width: 4000, height: 2000);
        var provider = new SkiaImagePreviewProvider(new SkiaPreviewMemoryImageSource(bytes));
        var preview = await provider.LoadAsync(CreateAsset("large.png"), 2560, 1600);

        Assert.Equal(2560, preview.Width);
        Assert.Equal(1280, preview.Height);
        Assert.Equal(preview.Width * 4, preview.RowBytes);
    }


    [Fact]
    public void GalleryPreviewCanBeComposedThroughTheSharedPixelBufferContract()
    {
        var bytes = CreatePng(
            SKAlphaType.Unpremul,
            SKColors.Transparent,
            new SKColor(80, 120, 200, 180),
            width: 128,
            height: 64);

        ImagePreview preview;
        using (var stream = new MemoryStream(bytes, writable: false))
            preview = SkiaGalleryThumbnailRenderer.DecodePreview(stream, 64, 64);

        Assert.Equal(64, preview.Width);
        Assert.Equal(32, preview.Height);
        Assert.Equal(preview.Width * 4, preview.RowBytes);

        var tile = SkiaGalleryThumbnailRenderer.ComposeGalleryTile(preview, tileSize: 192);

        Assert.Equal(192, tile.Width);
        Assert.Equal(192, tile.Height);
        Assert.Equal(tile.Width * 4, tile.RowBytes);
    }

    [Fact]
    public void DecodesGalleryTileDirectlyToNativeBgraPremultipliedBitmap()
    {
        var bytes = CreatePng(SKAlphaType.Unpremul, SKColors.Transparent, new SKColor(80, 120, 200, 180));
        using var stream = new MemoryStream(bytes, writable: false);

        using var tile = SkiaGalleryThumbnailRenderer.DecodeGalleryTileBitmap(stream, tileSize: 192);

        Assert.Equal(192, tile.Width);
        Assert.Equal(192, tile.Height);
        Assert.Equal(SKColorType.Bgra8888, tile.Info.ColorType);
        Assert.Equal(SKAlphaType.Premul, tile.Info.AlphaType);
        Assert.True(tile.RowBytes >= tile.Width * 4);
    }

    private static ImageAsset CreateAsset(string name) =>
        new(name, "test", name, "image/png", null, null);

    private static byte[] CreatePng(SKAlphaType alphaType, SKColor first, SKColor second, int width = 2, int height = 1)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, alphaType));
        bitmap.Erase(first);
        bitmap.SetPixel(width - 1, 0, second);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    
}
