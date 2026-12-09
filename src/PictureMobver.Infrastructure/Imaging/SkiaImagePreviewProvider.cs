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
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _decodeSlots = new SemaphoreSlim(Math.Clamp(maxConcurrentDecodes, 1, 4));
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
                stream, maxWidth, maxHeight, out var result, out _, asset.DisplayName);
            if (bitmap is not null)
                return SkiaBitmapDecoder.ToPreview(bitmap);

            // Some codecs reject BGRA output for scaled decoding. Retry with RGBA,
            // but keep the same bounded dimensions: never decode the full source as fallback.
            cancellationToken.ThrowIfCancellationRequested();
            await using var fallbackStream = await _source.OpenReadAsync(asset, cancellationToken).ConfigureAwait(false);
            using var fallbackBitmap = SkiaBitmapDecoder.TryDecodeBounded(
                fallbackStream,
                maxWidth,
                maxHeight,
                out var fallbackResult,
                out _,
                asset.DisplayName,
                SKColorType.Rgba8888,
                SKAlphaType.Premul);
            if (fallbackBitmap is null)
                throw new InvalidDataException(
                    $"Image decode failed ({result}); bounded RGBA fallback failed ({fallbackResult}): {asset.DisplayName}");

            using var normalized = SkiaBitmapDecoder.ResizeAndNormalize(
                fallbackBitmap, maxWidth, maxHeight);
            return SkiaBitmapDecoder.ToPreview(normalized);
        }
        finally
        {
            _decodeSlots.Release();
        }
    }
}
