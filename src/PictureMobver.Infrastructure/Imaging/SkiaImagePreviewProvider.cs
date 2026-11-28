using System.Runtime.InteropServices;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// Produces bounded-size previews. The normal path decodes directly into a reduced bitmap.
/// A second decoder path is used for files that a codec can identify but cannot decode
/// through GetPixels (seen with some JPEG variants and damaged metadata).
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
            throw new ArgumentOutOfRangeException(nameof(maxWidth));

        await _decodeSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var stream = await _source.OpenReadAsync(asset, cancellationToken).ConfigureAwait(false);
            using var codec = SKCodec.Create(stream);

            if (codec is null)
                return await DecodeFallbackAsync(asset, maxWidth, maxHeight, cancellationToken).ConfigureAwait(false);

            var sourceInfo = codec.Info;
            if (sourceInfo.Width <= 0 || sourceInfo.Height <= 0)
                throw new InvalidDataException($"Invalid image dimensions: {asset.DisplayName}");

            var (width, height) = GetTargetSize(sourceInfo.Width, sourceInfo.Height, maxWidth, maxHeight);
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            var result = codec.GetPixels(info, bitmap.GetPixels());

            if (result is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                return ToPreview(bitmap);

            // Re-open the source because the codec has consumed the original stream.
            return await DecodeFallbackAsync(asset, maxWidth, maxHeight, cancellationToken, result).ConfigureAwait(false);
        }
        finally
        {
            _decodeSlots.Release();
        }
    }

    private async Task<ImagePreview> DecodeFallbackAsync(
        ImageAsset asset,
        int maxWidth,
        int maxHeight,
        CancellationToken cancellationToken,
        SKCodecResult? codecResult = null)
    {
        await using var stream = await _source.OpenReadAsync(asset, cancellationToken).ConfigureAwait(false);
        using var decoded = SKBitmap.Decode(stream);

        if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0)
        {
            var detail = codecResult is null ? "codec was unavailable" : $"codec returned {codecResult}";
            throw new InvalidDataException($"Unable to decode '{asset.DisplayName}' ({detail}). The file may be damaged or use an unsupported JPEG variant.");
        }

        var (width, height) = GetTargetSize(decoded.Width, decoded.Height, maxWidth, maxHeight);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var scaled = new SKBitmap(info);

        if (!decoded.ScalePixels(scaled, new SKSamplingOptions(SKFilterMode.Linear)))
            throw new InvalidDataException($"Fallback scaling failed for '{asset.DisplayName}'.");

        return ToPreview(scaled);
    }

    private static (int Width, int Height) GetTargetSize(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight)
    {
        var scale = Math.Min(1d, Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight));
        return (
            Math.Max(1, (int)Math.Round(sourceWidth * scale)),
            Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }

    private static ImagePreview ToPreview(SKBitmap bitmap)
    {
        var pixels = new byte[bitmap.RowBytes * bitmap.Height];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);
        return new ImagePreview(bitmap.Width, bitmap.Height, bitmap.RowBytes, pixels);
    }
}
