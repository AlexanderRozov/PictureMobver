using System.Runtime.InteropServices;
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
            using var codec = SKCodec.Create(stream)
                ?? throw new InvalidDataException($"Unsupported image: {asset.DisplayName}");

            var sourceInfo = codec.Info;
            if (sourceInfo.Width <= 0 || sourceInfo.Height <= 0)
                throw new InvalidDataException($"Invalid image dimensions: {asset.DisplayName}");

            var targetInfo = CreateTargetInfo(sourceInfo.Width, sourceInfo.Height, maxWidth, maxHeight);
            using var bitmap = new SKBitmap(targetInfo);

            // Never pass codec.Info through to the UI. Indexed, grayscale, 16-bit and
            // opaque sources are all converted by Skia into this canonical format.
            var result = codec.GetPixels(targetInfo, bitmap.GetPixels());
            if (result is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                return ToPreview(bitmap);

            // A few codec/source combinations reject direct conversion to the requested
            // output buffer. Retry through Skia's bitmap decoder and an explicit canvas
            // conversion; this also normalizes the source alpha type before Avalonia sees it.
            cancellationToken.ThrowIfCancellationRequested();
            await using var fallbackStream = await _source.OpenReadAsync(asset, cancellationToken).ConfigureAwait(false);
            using var decoded = SKBitmap.Decode(fallbackStream);
            if (decoded is null)
                throw new InvalidDataException($"Image decode failed ({result}) and fallback decoding failed: {asset.DisplayName}");

            using var normalized = new SKBitmap(targetInfo);
            using (var canvas = new SKCanvas(normalized))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(decoded, new SKRect(0, 0, targetInfo.Width, targetInfo.Height));
                canvas.Flush();
            }

            return ToPreview(normalized);
        }
        finally
        {
            _decodeSlots.Release();
        }
    }

    private static SKImageInfo CreateTargetInfo(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight)
    {
        var scale = Math.Min(1d, Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight));
        var width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var height = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        return new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
    }

    private static ImagePreview ToPreview(SKBitmap bitmap)
    {
        var byteCount = checked(bitmap.RowBytes * bitmap.Height);
        var pixels = new byte[byteCount];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, byteCount);
        return new ImagePreview(bitmap.Width, bitmap.Height, bitmap.RowBytes, pixels);
    }
}
