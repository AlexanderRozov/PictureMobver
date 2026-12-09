using Avalonia;
using Avalonia.Media.Imaging;
using PictureMobver.Core.Models;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PictureMobver.App;

/// <summary>Transfers Skia's canonical BGRA preview buffer into an Avalonia-owned surface.</summary>
internal static class SkiaPreviewBitmapFactory
{

    /// <summary>
    /// Builds a square gallery tile with a softly blurred ambient backdrop and a
    /// contain-fitted foreground image. Transparent pixels remain visually readable.
    /// </summary>
    public static WriteableBitmap CreateGalleryTile(ImagePreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (preview.Width <= 0 || preview.Height <= 0 ||
            preview.RowBytes < preview.Width * 4 ||
            preview.Pixels.Length < checked(preview.RowBytes * preview.Height))
            throw new InvalidDataException("The Skia preview buffer has invalid dimensions or stride.");

        var sourceInfo = new SKImageInfo(
            preview.Width, preview.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var source = new SKBitmap(sourceInfo);
        var sourceCopyLength = preview.Width * 4;
        for (var y = 0; y < preview.Height; y++)
        {
            Marshal.Copy(
                preview.Pixels,
                y * preview.RowBytes,
                IntPtr.Add(source.GetPixels(), y * source.RowBytes),
                sourceCopyLength);
        }

        const int size = 360;
        using var output = new SKBitmap(new SKImageInfo(
            size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(output))
        {
            canvas.Clear(new SKColor(18, 21, 27));
            var sourceRect = new SKRect(0, 0, source.Width, source.Height);
            var coverScale = Math.Max((float)size / source.Width, (float)size / source.Height);
            var coverWidth = source.Width * coverScale;
            var coverHeight = source.Height * coverScale;
            var coverRect = new SKRect(
                (size - coverWidth) / 2f,
                (size - coverHeight) / 2f,
                (size + coverWidth) / 2f,
                (size + coverHeight) / 2f);

            using var blur = SKImageFilter.CreateBlur(18, 18);
            using var backdropPaint = new SKPaint
            {
                IsAntialias = true,
                ImageFilter = blur
            };
            canvas.DrawBitmap(source, sourceRect, coverRect, backdropPaint);
            canvas.DrawColor(new SKColor(8, 12, 18, 150), SKBlendMode.SrcOver);

            const float inset = 16f;
            var containScale = Math.Min(
                (size - inset * 2) / source.Width,
                (size - inset * 2) / source.Height);
            var containWidth = source.Width * containScale;
            var containHeight = source.Height * containScale;
            var containRect = new SKRect(
                (size - containWidth) / 2f,
                (size - containHeight) / 2f,
                (size + containWidth) / 2f,
                (size + containHeight) / 2f);

            using var clip = new SKPath();
            clip.AddRoundRect(containRect, 10, 10);
            using var imagePaint = new SKPaint { IsAntialias = true };
            canvas.Save();
            canvas.ClipPath(clip, antialias: true);
            canvas.DrawBitmap(source, sourceRect, containRect, imagePaint);
            canvas.Restore();

            using var borderPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2,
                Color = new SKColor(255, 255, 255, 55)
            };
            canvas.DrawRoundRect(containRect, 10, 10, borderPaint);
            canvas.Flush();
        }

        var outputBytes = new byte[checked(output.RowBytes * output.Height)];
        Marshal.Copy(output.GetPixels(), outputBytes, 0, outputBytes.Length);
        return Create(new ImagePreview(output.Width, output.Height, output.RowBytes, outputBytes));
    }

    public static WriteableBitmap Create(ImagePreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (preview.Width <= 0 || preview.Height <= 0 ||
            preview.RowBytes < preview.Width * 4 ||
            preview.Pixels.Length < checked(preview.RowBytes * preview.Height))
            throw new InvalidDataException("The Skia preview buffer has invalid dimensions or stride.");

        var bitmap = new WriteableBitmap(
            new PixelSize(preview.Width, preview.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        try
        {
            using var target = bitmap.Lock();
            var copyLength = preview.Width * 4;
            for (var y = 0; y < preview.Height; y++)
            {
                Marshal.Copy(
                    preview.Pixels,
                    y * preview.RowBytes,
                    IntPtr.Add(target.Address, y * target.RowBytes),
                    copyLength);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
