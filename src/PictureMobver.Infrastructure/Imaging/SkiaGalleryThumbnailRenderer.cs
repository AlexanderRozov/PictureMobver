using PictureMobver.Core.Models;
using SkiaSharp;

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
        return SkiaBitmapDecoder.ToPreview(bitmap);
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
        return SkiaBitmapDecoder.ToPreview(tile);
    }

    public static ImagePreview ComposeGalleryTile(ImagePreview preview, int tileSize = 360)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ValidateTileSize(tileSize);
        using var source = SkiaBitmapDecoder.FromPreview(preview);
        using var output = ComposeGalleryTileBitmap(source, tileSize);
        return SkiaBitmapDecoder.ToPreview(output);
    }

    private static SKBitmap DecodeBitmap(Stream stream, int maxWidth, int maxHeight) =>
        SkiaBitmapDecoder.DecodeBounded(stream, maxWidth, maxHeight);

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
                    canvas.DrawBitmap(source, sourceRect, coverRect, SkiaBitmapDecoder.ResizeSampling, backdropPaint);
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
                    canvas.DrawBitmap(source, sourceRect, containRect, SkiaBitmapDecoder.ResizeSampling, imagePaint);
                    canvas.Restore();
                }

                using SKPaint borderPaint = drawPorderPaint(tileSize);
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


    public static byte borderR { get; set; } = 255;
    public static byte borderG { get; set; } = 255;
    public static byte borderB { get; set; } = 255;

    public static byte borderAlpha { get; set; } = 72;

    private static SKPaint drawPorderPaint(int tileSize)
    {
        return new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1, tileSize / 180f),
            Color = new SKColor(borderR,borderG,borderB,borderAlpha)
        };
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
}
