using Avalonia;
using Avalonia.Media.Imaging;
using PictureMobver.Core.Models;
using System.Runtime.InteropServices;

namespace PictureMobver.App;

/// <summary>Transfers Skia's canonical BGRA preview buffer into an Avalonia-owned surface.</summary>
internal static class SkiaPreviewBitmapFactory
{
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
