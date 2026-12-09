using Avalonia.Media.Imaging;
using System.Diagnostics;

namespace PictureMobver.App;

/// <summary>
/// Decodes staged viewer media into Avalonia bitmaps.
/// The window remains responsible for displaying and disposing the returned bitmap.
/// </summary>
internal sealed class GalleryViewerImagePresenter
{
    // The viewer is normally displayed in a 1200x850 window with up to 300% zoom.
    // 3072px is sufficient for the common viewing path while avoiding oversized
    // 4096px bitmaps and their additional decode/resampling cost.
    private const int MaxPreviewWidth = 3072;

    public Task<Bitmap> DecodeFileAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, 128 * 1024, FileOptions.SequentialScan);

            var stopwatch = Stopwatch.StartNew();
            var bitmap = DecodeOwnedBitmap(
                () => Bitmap.DecodeToWidth(
                    stream,
                    MaxPreviewWidth,
                    BitmapInterpolationMode.MediumQuality),
                cancellationToken);
            stopwatch.Stop();

            Trace.WriteLine(
                $"[GalleryViewer.Decode] path='{path}' elapsedMs={stopwatch.Elapsed.TotalMilliseconds:F1} " +
                $"size={bitmap.PixelSize.Width}x{bitmap.PixelSize.Height} " +
                $"decodedBytes~={(long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4:N0}");

            return bitmap;
        }, cancellationToken);
    }

    public Task<Bitmap> DecodePngAsync(
        byte[] pngBytes,
        bool limitWidth,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(pngBytes, writable: false);
            return DecodeOwnedBitmap(
                () => limitWidth
                    ? Bitmap.DecodeToWidth(stream, MaxPreviewWidth, BitmapInterpolationMode.MediumQuality)
                    : new Bitmap(stream),
                cancellationToken);
        }, cancellationToken);
    }

    private static Bitmap DecodeOwnedBitmap(Func<Bitmap> decode, CancellationToken cancellationToken)
    {
        var bitmap = decode();
        if (cancellationToken.IsCancellationRequested)
        {
            bitmap.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return bitmap;
    }
}
