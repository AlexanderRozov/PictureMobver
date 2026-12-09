using PictureMobver.Core.Models;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// Decodes a stream to a bounded BGRA preview using Skia. The returned pixel buffer is
/// detached from native Skia memory and can safely cross to the UI dispatcher.
/// </summary>
public static class SkiaImageDecoder
{
    public static ImagePreview Decode(Stream stream, int maxWidth, int maxHeight)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxWidth <= 0 || maxHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxWidth));

        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException("Skia could not identify the image format.");

        var source = codec.Info;
        if (source.Width <= 0 || source.Height <= 0)
            throw new InvalidDataException("The image has invalid dimensions.");

        var scale = Math.Min(1d, Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var targetInfo = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);

        using var bitmap = new SKBitmap(targetInfo);
        var result = codec.GetPixels(targetInfo, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new InvalidDataException($"Skia image decode failed: {result}.");

        var byteCount = checked(bitmap.RowBytes * bitmap.Height);
        var pixels = new byte[byteCount];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, byteCount);
        return new ImagePreview(bitmap.Width, bitmap.Height, bitmap.RowBytes, pixels);
    }
}
