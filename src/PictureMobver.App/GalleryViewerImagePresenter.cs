using Avalonia.Media.Imaging;

namespace PictureMobver.App;

/// <summary>
/// Decodes staged viewer media into Avalonia bitmaps.
/// The window remains responsible for displaying and disposing the returned bitmap.
/// </summary>
internal sealed class GalleryViewerImagePresenter
{
    private const int MaxPreviewWidth = 4096;

    public Task<Bitmap> DecodeFileAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
            return DecodeOwnedBitmap(() => Bitmap.DecodeToWidth(stream, MaxPreviewWidth), cancellationToken);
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
                () => limitWidth ? Bitmap.DecodeToWidth(stream, MaxPreviewWidth) : new Bitmap(stream),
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
