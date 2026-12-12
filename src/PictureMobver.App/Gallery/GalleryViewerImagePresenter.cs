using Avalonia.Media.Imaging;
using PictureMobver.App.Factory;
using PictureMobver.Application.Imaging;

namespace PictureMobver.App.Gallery;

/// <summary>
/// Converts UI-neutral decoded pixel buffers into Avalonia-owned bitmaps.
/// Image decoding itself is delegated to the Infrastructure adapter.
/// </summary>
internal sealed class GalleryViewerImagePresenter
{
    private static readonly SemaphoreSlim DecodeSlot = new(1, 1);
    private const int MaximumPreviewDimension = ImageDecodeLimits.MaximumImageDimension;

    private readonly IImageFilePreviewDecoder _decoder;

    public GalleryViewerImagePresenter(IImageFilePreviewDecoder decoder) =>
        _decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));

    public async Task<Bitmap> DecodeFileAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        await DecodeSlot.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var preview = await _decoder.DecodeFileAsync(
                path, MaximumPreviewDimension, MaximumPreviewDimension, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return SkiaPreviewBitmapFactory.Create(preview);
        }
        finally
        {
            DecodeSlot.Release();
        }
    }

    public async Task<Bitmap> DecodePngAsync(
        byte[] pngBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        cancellationToken.ThrowIfCancellationRequested();

        await DecodeSlot.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var preview = await _decoder.DecodeAsync(
                pngBytes,
                MaximumPreviewDimension,
                MaximumPreviewDimension,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return SkiaPreviewBitmapFactory.Create(preview);
        }
        finally
        {
            DecodeSlot.Release();
        }
    }
}
