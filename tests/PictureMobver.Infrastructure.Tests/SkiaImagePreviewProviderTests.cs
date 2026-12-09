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
    public async Task Preview_FallsBackToBoundedNativeDecodeWhenPngRejectsScaledDecode()
    {
        var bytes = CreatePng(
            SKAlphaType.Unpremul,
            SKColors.Transparent,
            new SKColor(200, 100, 50, 128),
            width: 886,
            height: 2048);
        var provider = new SkiaImagePreviewProvider(new SkiaPreviewMemoryImageSource(bytes));

        var preview = await provider.LoadAsync(CreateAsset("scaled-fallback.png"), 2560, 1600);

        Assert.Equal(692, preview.Width);
        Assert.Equal(1600, preview.Height);
        Assert.Equal(preview.Width * 4, preview.RowBytes);
        Assert.True((long)preview.Width * preview.Height <= SkiaBitmapDecoder.MaximumPreviewPixels);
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
    public async Task Preview_UsesCodecSupportedScaleForLargeJpeg()
    {
        using var source = new SKBitmap(new SKImageInfo(
            4000, 2000, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(source);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        var provider = new SkiaImagePreviewProvider(
            new SkiaPreviewMemoryImageSource(encoded.ToArray()));

        var preview = await provider.LoadAsync(
            CreateAsset("large-scaled.jpg"), 2560, 1600);

        Assert.True(preview.Width <= 2560);
        Assert.True(preview.Height <= 1600);
        Assert.True((long)preview.Width * preview.Height <= SkiaBitmapDecoder.MaximumPreviewPixels);
        Assert.Equal(preview.Width * 4, preview.RowBytes);
    }

    [Fact]
    public async Task Preview_RespectsGlobalPixelBudgetWhenRequestedBoundsAreHuge()
    {
        var bytes = CreatePng(
            SKAlphaType.Opaque,
            SKColors.White,
            SKColors.Black,
            width: 3000,
            height: 2000);
        var provider = new SkiaImagePreviewProvider(new SkiaPreviewMemoryImageSource(bytes));

        var preview = await provider.LoadAsync(CreateAsset("six-megapixel.png"), 20_000, 20_000);

        Assert.True((long)preview.Width * preview.Height <= SkiaBitmapDecoder.MaximumPreviewPixels);
        Assert.True(preview.Width <= SkiaBitmapDecoder.MaximumPreviewDimension);
        Assert.True(preview.Height <= SkiaBitmapDecoder.MaximumPreviewDimension);
        Assert.True(preview.Width < 3000);
        Assert.True(preview.Height < 2000);
        Assert.Equal(preview.Width * 4, preview.RowBytes);
    }

    [Fact]
    public void BoundedRgbaFallback_CanBeNormalizedToCanonicalPreview()
    {
        var bytes = CreatePng(
            SKAlphaType.Unpremul,
            SKColors.Transparent,
            new SKColor(200, 100, 50, 128),
            width: 400,
            height: 200);
        using var stream = new MemoryStream(bytes, writable: false);
        using var decoded = SkiaBitmapDecoder.TryDecodeBounded(
            stream,
            100,
            100,
            out var result,
            out _,
            "rgba-fallback.png",
            SKColorType.Rgba8888,
            SKAlphaType.Premul);

        Assert.NotNull(decoded);
        Assert.Equal(SKCodecResult.Success, result);
        Assert.Equal(100, decoded.Width);
        Assert.Equal(50, decoded.Height);

        using var normalized = SkiaBitmapDecoder.ResizeAndNormalize(decoded, 100, 100);
        var preview = SkiaBitmapDecoder.ToPreview(normalized);

        Assert.Equal(SKColorType.Bgra8888, normalized.Info.ColorType);
        Assert.Equal(SKAlphaType.Premul, normalized.Info.AlphaType);
        Assert.Equal(100, preview.Width);
        Assert.Equal(50, preview.Height);
    }

    [Fact]
    public async Task Preview_KeepsRotatedImageInsideNonSquareBounds()
    {
        using var source = new SKBitmap(new SKImageInfo(400, 200, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(source);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        var bytes = AddExifOrientation(encoded.ToArray(), 6);
        var provider = new SkiaImagePreviewProvider(new SkiaPreviewMemoryImageSource(bytes));

        var preview = await provider.LoadAsync(CreateAsset("bounded-rotated.jpg"), 200, 100);

        Assert.Equal(50, preview.Width);
        Assert.Equal(100, preview.Height);
        Assert.True(preview.Width <= 200);
        Assert.True(preview.Height <= 100);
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

    [Fact]
    public async Task Preview_AppliesExifRotationAndSwapsDimensions()
    {
        using var source = new SKBitmap(new SKImageInfo(80, 48, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.Erase(SKColors.White);
        using (var canvas = new SKCanvas(source))
        using (var paint = new SKPaint { Color = SKColors.Red })
        {
            canvas.DrawRect(new SKRect(0, 0, 20, 20), paint);
            canvas.Flush();
        }

        using var image = SKImage.FromBitmap(source);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 100);
        var bytes = AddExifOrientation(encoded.ToArray(), 6);
        var provider = new SkiaImagePreviewProvider(new SkiaPreviewMemoryImageSource(bytes));

        var preview = await provider.LoadAsync(CreateAsset("rotated.jpg"), 256, 256);

        Assert.Equal(48, preview.Width);
        Assert.Equal(80, preview.Height);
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
