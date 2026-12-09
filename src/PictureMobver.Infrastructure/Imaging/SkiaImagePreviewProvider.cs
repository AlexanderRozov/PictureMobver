using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// Produces bounded-size previews in a single, Avalonia-compatible pixel format.
/// All returned pixels are BGRA8888 with premultiplied alpha.
/// </summary>
public sealed class SkiaImagePreviewProvider : IImagePreviewProvider
{
    private readonly IImageSourceProvider _source;
    private readonly SemaphoreSlim _decodeSlots;

    public SkiaImagePreviewProvider(IImageSourceProvider source, int maxConcurrentDecodes = 2)
    {
        _source = source;
        _decodeSlots = new SemaphoreSlim(Math.Max(1, maxConcurrentDecodes));
    }

    public async Task<ImagePreview> LoadAsync(ImageAsset asset, int maxWidth, int maxHeight, CancellationToken cancellationToken = default)
    {
        if (maxWidth <= 0 || maxHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxWidth), "Preview dimensions must be positive.");

        await _decodeSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var stream = await _source.OpenReadAsync(asset, cancellationToken).ConfigureAwait(false);
            // Never pass codec.Info through to the UI. Indexed, grayscale, 16-bit and
            // opaque sources are converted by the shared decoder into canonical BGRA.
            using var bitmap = SkiaBitmapDecoder.TryDecodeBounded(
                stream, maxWidth, maxHeight, out var result, asset.DisplayName);
            if (bitmap is not null)
                return SkiaBitmapDecoder.ToPreview(bitmap);

            // A few codec/source combinations reject direct conversion to the requested
            // output buffer. Retry through Skia's bitmap decoder and an explicit canvas
            // conversion; this also normalizes the source alpha type before Avalonia sees it.
            cancellationToken.ThrowIfCancellationRequested();
            await using var fallbackInfoStream = await _source.OpenReadAsync(asset, cancellationToken).ConfigureAwait(false);
            using var fallbackCodec = SKCodec.Create(fallbackInfoStream);
            var fallbackOrigin = fallbackCodec?.EncodedOrigin ?? SKEncodedOrigin.TopLeft;

            await using var fallbackStream = await _source.OpenReadAsync(asset, cancellationToken).ConfigureAwait(false);
            using var decoded = SKBitmap.Decode(fallbackStream);
            if (decoded is null)
                throw new InvalidDataException($"Image decode failed ({result}) and fallback decoding failed: {asset.DisplayName}");

            using var oriented = fallbackOrigin == SKEncodedOrigin.TopLeft
                ? null
                : SkiaImageOrientation.Apply(decoded, fallbackOrigin);
            using var normalized = SkiaBitmapDecoder.ResizeAndNormalize(
                oriented ?? decoded, maxWidth, maxHeight);
            return SkiaBitmapDecoder.ToPreview(normalized);
        }
        finally
        {
            _decodeSlots.Release();
        }
    }
}
