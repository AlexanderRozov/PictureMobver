using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PictureMobver.Core.Models;
using PictureMobver.Application.Imaging;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PictureMobver.App.Factory;

/// <summary>Copies a Skia BGRA preview buffer into an Avalonia-owned writable surface.</summary>
internal static class SkiaPreviewBitmapFactory
{
    public const int MaximumImageDimension = ImageDecodeLimits.MaximumImageDimension;

    public static unsafe WriteableBitmap Create(SKBitmap preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var info = preview.Info;
        if (info.Width <= 0 || info.Height <= 0 ||
            info.Width > MaximumImageDimension || info.Height > MaximumImageDimension ||
            (long)preview.RowBytes * info.Height > ImageDecodeLimits.MaximumDecodedImageBytes ||
            info.ColorType != SKColorType.Bgra8888 ||
            info.AlphaType != SKAlphaType.Premul ||
            preview.RowBytes < checked(info.Width * 4) ||
            preview.GetPixels() == IntPtr.Zero)
            throw new InvalidDataException("The Skia bitmap has invalid dimensions or pixel format.");

        var bitmap = new WriteableBitmap(
            new PixelSize(info.Width, info.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        try
        {
            using var target = bitmap.Lock();
            var rowLength = checked(info.Width * 4);
            var sourceBase = (byte*)preview.GetPixels().ToPointer();
            var targetBase = (byte*)target.Address.ToPointer();
            for (var y = 0; y < info.Height; y++)
            {
                Buffer.MemoryCopy(
                    sourceBase + (long)y * preview.RowBytes,
                    targetBase + (long)y * target.RowBytes,
                    target.RowBytes,
                    rowLength);
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public static WriteableBitmap Create(ImagePreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (preview.Width <= 0 || preview.Height <= 0 ||
            preview.Width > MaximumImageDimension || preview.Height > MaximumImageDimension ||
            (long)preview.RowBytes * preview.Height > ImageDecodeLimits.MaximumDecodedImageBytes ||
            preview.Pixels.Length > ImageDecodeLimits.MaximumDecodedImageBytes ||
            preview.RowBytes < checked(preview.Width * 4) ||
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
            var rowLength = checked(preview.Width * 4);
            for (var y = 0; y < preview.Height; y++)
            {
                Marshal.Copy(
                    preview.Pixels,
                    y * preview.RowBytes,
                    IntPtr.Add(target.Address, y * target.RowBytes),
                    rowLength);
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
