using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// Produces bounded-size previews. Large originals are decoded directly into a reduced
/// target bitmap instead of allocating a full-resolution bitmap for the viewer.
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
        if (maxWidth <= 0 || maxHeight <= 0) throw new ArgumentOutOfRangeException(nameof(maxWidth));
        await _decodeSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var stream = await _source.OpenReadAsync(asset, cancellationToken).ConfigureAwait(false);
            using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException($"Unsupported image: {asset.DisplayName}");
            var sourceInfo = codec.Info;
            var scale = Math.Min(1d, Math.Min((double)maxWidth / sourceInfo.Width, (double)maxHeight / sourceInfo.Height));
            var width = Math.Max(1, (int)Math.Round(sourceInfo.Width * scale));
            var height = Math.Max(1, (int)Math.Round(sourceInfo.Height * scale));
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            var result = codec.GetPixels(info, bitmap.GetPixels());
            if (result is not SKCodecResult.Success and not SKCodecResult.IncompleteInput)
                throw new InvalidDataException($"Image decode failed ({result}): {asset.DisplayName}");

            var pixels = new byte[bitmap.RowBytes * bitmap.Height];
            System.Runtime.InteropServices.Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);
            return new ImagePreview(bitmap.Width, bitmap.Height, bitmap.RowBytes, pixels);
        }
        finally
        {
            _decodeSlots.Release();
        }
    }
}
