using PictureMobver.Core.Models;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// Decodes gallery images with Skia and composes a polished square tile:
/// blurred cover backdrop, dark ambient overlay, checkerboard transparency preview,
/// contained foreground image and a subtle rounded edge.
/// </summary>
public static class SkiaGalleryThumbnailRenderer
{
    public static ImagePreview DecodePreview(Stream stream, int maxWidth, int maxHeight)
    {
        using var bitmap = DecodeBitmap(stream, maxWidth, maxHeight);
        return ToPreview(bitmap);
    }

    /// <summary>
    /// Decodes and composes a gallery tile directly into a native Skia bitmap.
    /// The caller owns and must dispose the returned bitmap.
    /// </summary>
    public static SKBitmap DecodeGalleryTileBitmap(Stream stream, int tileSize = 360)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateTileSize(tileSize);
        using var decoded = DecodeBitmap(stream, 420, 420);
        return ComposeGalleryTileBitmap(decoded, tileSize);
    }

    /// <summary>Compatibility overload for callers that require the Core ImagePreview contract.</summary>
    public static ImagePreview DecodeGalleryTile(Stream stream, int tileSize = 360)
    {
        using var tile = DecodeGalleryTileBitmap(stream, tileSize);
        return ToPreview(tile);
    }

    public static ImagePreview ComposeGalleryTile(ImagePreview preview, int tileSize = 360)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ValidateTileSize(tileSize);
        if (preview.Width <= 0 || preview.Height <= 0 ||
            preview.RowBytes < checked(preview.Width * 4) ||
            preview.Pixels.Length < checked(preview.RowBytes * preview.Height))
            throw new InvalidDataException("The Skia preview buffer has invalid dimensions or stride.");

        var sourceInfo = new SKImageInfo(
            preview.Width, preview.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var source = new SKBitmap(sourceInfo);
        var rowBytes = checked(preview.Width * 4);
        for (var y = 0; y < preview.Height; y++)
        {
            Marshal.Copy(
                preview.Pixels,
                y * preview.RowBytes,
                IntPtr.Add(source.GetPixels(), y * source.RowBytes),
                rowBytes);
        }

        using var output = ComposeGalleryTileBitmap(source, tileSize);
        return ToPreview(output);
    }

    private static SKBitmap DecodeBitmap(Stream stream, int maxWidth, int maxHeight)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxWidth <= 0 || maxHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxWidth));

        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException("Skia could not identify the image format.");
        var source = codec.Info;
        if (source.Width <= 0 || source.Height <= 0)
            throw new InvalidDataException("The image has invalid dimensions.");

        var scale = Math.Min(1d, Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        try
        {
            var result = codec.GetPixels(info, bitmap.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                throw new InvalidDataException($"Skia image decode failed: {result}.");
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static void ValidateTileSize(int tileSize)
    {
        if (tileSize < 64 || tileSize > 1024)
            throw new ArgumentOutOfRangeException(nameof(tileSize));
    }

    private static SKBitmap ComposeGalleryTileBitmap(SKBitmap source, int tileSize)
    {
        var output = new SKBitmap(new SKImageInfo(
            tileSize, tileSize, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            using (var canvas = new SKCanvas(output))
            {
                canvas.Clear(new SKColor(19, 22, 28));
                var sourceRect = new SKRect(0, 0, source.Width, source.Height);

                var coverScale = Math.Max((float)tileSize / source.Width, (float)tileSize / source.Height);
                var coverWidth = source.Width * coverScale;
                var coverHeight = source.Height * coverScale;
                var coverRect = new SKRect(
                    (tileSize - coverWidth) / 2f,
                    (tileSize - coverHeight) / 2f,
                    (tileSize + coverWidth) / 2f,
                    (tileSize + coverHeight) / 2f);

                using (var blur = SKImageFilter.CreateBlur(20, 20))
                using (var backdropPaint = new SKPaint { IsAntialias = true, ImageFilter = blur })
                    canvas.DrawBitmap(source, sourceRect, coverRect, backdropPaint);
                canvas.DrawColor(new SKColor(8, 11, 17, 158), SKBlendMode.SrcOver);

                var inset = tileSize * 0.045f;
                var containScale = Math.Min(
                    (tileSize - inset * 2) / source.Width,
                    (tileSize - inset * 2) / source.Height);
                var containWidth = source.Width * containScale;
                var containHeight = source.Height * containScale;
                var containRect = new SKRect(
                    (tileSize - containWidth) / 2f,
                    (tileSize - containHeight) / 2f,
                    (tileSize + containWidth) / 2f,
                    (tileSize + containHeight) / 2f);

                DrawTransparencyGrid(canvas, containRect, tileSize);
                using var clip = new SKPath();
                clip.AddRoundRect(containRect, tileSize * 0.025f, tileSize * 0.025f);
                using (var imagePaint = new SKPaint { IsAntialias = true })
                {
                    canvas.Save();
                    canvas.ClipPath(clip, antialias: true);
                    canvas.DrawBitmap(source, sourceRect, containRect, imagePaint);
                    canvas.Restore();
                }

                using var borderPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = Math.Max(1, tileSize / 180f),
                    Color = new SKColor(255, 255, 255, 72)
                };
                canvas.DrawRoundRect(containRect, tileSize * 0.025f, tileSize * 0.025f, borderPaint);
                canvas.Flush();
            }
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static void DrawTransparencyGrid(SKCanvas canvas, SKRect bounds, int tileSize)
    {
        using var paint = new SKPaint { IsAntialias = false };
        var cell = Math.Max(8, tileSize / 24);
        var left = (int)Math.Floor(bounds.Left / cell) * cell;
        var top = (int)Math.Floor(bounds.Top / cell) * cell;
        for (var y = top; y < bounds.Bottom; y += cell)
        {
            for (var x = left; x < bounds.Right; x += cell)
            {
                var alternate = ((x / cell) + (y / cell)) % 2 == 0;
                paint.Color = alternate
                    ? new SKColor(230, 234, 241)
                    : new SKColor(190, 198, 210);
                canvas.DrawRect(new SKRect(x, y, x + cell, y + cell), paint);
            }
        }
    }

    private static ImagePreview ToPreview(SKBitmap bitmap)
    {
        var byteCount = checked(bitmap.RowBytes * bitmap.Height);
        var pixels = new byte[byteCount];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, byteCount);
        return new ImagePreview(bitmap.Width, bitmap.Height, bitmap.RowBytes, pixels);
    }
}
