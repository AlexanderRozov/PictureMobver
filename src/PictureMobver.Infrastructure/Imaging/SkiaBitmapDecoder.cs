using PictureMobver.Core.Models;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// Shared bounded Skia decode policy for preview and gallery thumbnail pipelines.
/// Default output is BGRA8888 with premultiplied alpha; alternate decode formats
/// are normalized before crossing the ImagePreview boundary.
/// </summary>
internal static class SkiaBitmapDecoder
{
    internal const int MaximumPreviewDimension = 4096;
    internal const long MaximumPreviewPixels = 4_194_304;

    // Linear filtering avoids nearest-neighbour artifacts during thumbnail and preview downscaling.
    public static readonly SKSamplingOptions ResizeSampling = new(SKFilterMode.Linear);

    public static SKBitmap DecodeBounded(
        Stream stream,
        int maxWidth,
        int maxHeight,
        string? sourceName = null)
    {
        var bitmap = TryDecodeBounded(
            stream, maxWidth, maxHeight, out var result, out _, sourceName);
        return bitmap ?? throw new InvalidDataException(
            $"Skia image decode failed ({result}){FormatSourceName(sourceName)}.");
    }

    public static SKBitmap? TryDecodeBounded(
        Stream stream,
        int maxWidth,
        int maxHeight,
        out SKCodecResult result,
        out SKEncodedOrigin encodedOrigin,
        string? sourceName = null,
        SKColorType colorType = SKColorType.Bgra8888,
        SKAlphaType alphaType = SKAlphaType.Premul)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateBounds(maxWidth, maxHeight);

        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException(
                $"Skia could not identify the image format{FormatSourceName(sourceName)}.");

        encodedOrigin = codec.EncodedOrigin;
        var sourceInfo = codec.Info;
        if (sourceInfo.Width <= 0 || sourceInfo.Height <= 0)
            throw new InvalidDataException(
                $"The image has invalid dimensions{FormatSourceName(sourceName)}.");

        var swapsDimensions = codec.EncodedOrigin is
            SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var targetInfo = CreateTargetInfo(
            sourceInfo.Width,
            sourceInfo.Height,
            swapsDimensions ? maxHeight : maxWidth,
            swapsDimensions ? maxWidth : maxHeight,
            colorType,
            alphaType);
        var bitmap = new SKBitmap(targetInfo);
        try
        {
            var pixelAddress = bitmap.GetPixels();
            if (pixelAddress == IntPtr.Zero)
                throw new InvalidDataException("Skia could not allocate the bounded decode pixel buffer.");

            result = codec.GetPixels(targetInfo, pixelAddress);
            if (result == SKCodecResult.InvalidScale)
            {
                // Some formats (notably PNG) cannot decode to arbitrary scaled dimensions.
                // For reasonably sized sources, decode at native dimensions within the same
                // global pixel budget and resize in memory. Never use this fallback for huge
                // sources because that would defeat bounded decoding.
                bitmap.Dispose();
                bitmap = null!;

                if ((long)sourceInfo.Width * sourceInfo.Height > MaximumPreviewPixels)
                    return null;

                var nativeInfo = new SKImageInfo(
                    sourceInfo.Width, sourceInfo.Height, colorType, alphaType);
                using var nativeBitmap = new SKBitmap(nativeInfo);
                var nativeAddress = nativeBitmap.GetPixels();
                if (nativeAddress == IntPtr.Zero)
                    throw new InvalidDataException("Skia could not allocate the native fallback pixel buffer.");

                result = codec.GetPixels(nativeInfo, nativeAddress);
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                    return null;

                using var orientedNative = codec.EncodedOrigin == SKEncodedOrigin.TopLeft
                    ? null
                    : SkiaImageOrientation.Apply(nativeBitmap, codec.EncodedOrigin);

                var sourceForResize = orientedNative ?? nativeBitmap;
                var finalInfo = CreateTargetInfo(
                    sourceForResize.Width, sourceForResize.Height,
                    swapsDimensions ? maxHeight : maxWidth,
                    swapsDimensions ? maxWidth : maxHeight,
                    colorType, alphaType);

                var resized = new SKBitmap(finalInfo);
                try
                {
                    using var canvas = new SKCanvas(resized);
                    canvas.Clear(SKColors.Transparent);
                    canvas.DrawBitmap(
                        sourceForResize,
                        new SKRect(0, 0, finalInfo.Width, finalInfo.Height),
                        ResizeSampling);
                    canvas.Flush();
                    return resized;
                }
                catch
                {
                    resized.Dispose();
                    throw;
                }
            }

            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                bitmap.Dispose();
                return null;
            }

            if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
                return bitmap;

            var oriented = SkiaImageOrientation.Apply(bitmap, codec.EncodedOrigin);
            bitmap.Dispose();
            return oriented;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public static SKBitmap ResizeAndNormalize(
        SKBitmap source,
        int maxWidth,
        int maxHeight)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateBounds(maxWidth, maxHeight);

        if (source.Width <= 0 || source.Height <= 0)
            throw new InvalidDataException("The source bitmap has invalid dimensions.");

        var targetInfo = CreateTargetInfo(
            source.Width, source.Height, maxWidth, maxHeight,
            SKColorType.Bgra8888, SKAlphaType.Premul);
        var normalized = new SKBitmap(targetInfo);
        try
        {
            using var canvas = new SKCanvas(normalized);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(
                source,
                new SKRect(0, 0, targetInfo.Width, targetInfo.Height),
                ResizeSampling);
            canvas.Flush();
            return normalized;
        }
        catch
        {
            normalized.Dispose();
            throw;
        }
    }

    public static ImagePreview ToPreview(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var pixelAddress = bitmap.GetPixels();
        if (bitmap.Width <= 0 || bitmap.Height <= 0 ||
            bitmap.Info.ColorType != SKColorType.Bgra8888 ||
            bitmap.Info.AlphaType != SKAlphaType.Premul ||
            bitmap.RowBytes < checked(bitmap.Width * 4) ||
            pixelAddress == IntPtr.Zero)
            throw new InvalidDataException("The decoded bitmap is not canonical BGRA premultiplied data.");

        var byteCount = checked(bitmap.RowBytes * bitmap.Height);
        var pixels = new byte[byteCount];
        Marshal.Copy(pixelAddress, pixels, 0, byteCount);
        return new ImagePreview(bitmap.Width, bitmap.Height, bitmap.RowBytes, pixels);
    }

    public static SKBitmap FromPreview(ImagePreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (preview.Width <= 0 || preview.Height <= 0 ||
            preview.RowBytes < checked(preview.Width * 4) ||
            preview.Pixels.Length < checked(preview.RowBytes * preview.Height))
            throw new InvalidDataException("The preview buffer has invalid dimensions or stride.");

        var bitmap = new SKBitmap(new SKImageInfo(
            preview.Width, preview.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            var pixelAddress = bitmap.GetPixels();
            if (pixelAddress == IntPtr.Zero)
                throw new InvalidDataException("Skia could not allocate the preview bitmap pixel buffer.");

            var rowLength = checked(preview.Width * 4);
            for (var y = 0; y < preview.Height; y++)
            {
                Marshal.Copy(
                    preview.Pixels,
                    y * preview.RowBytes,
                    IntPtr.Add(pixelAddress, y * bitmap.RowBytes),
                    rowLength);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static SKImageInfo CreateTargetInfo(
        int sourceWidth,
        int sourceHeight,
        int maxWidth,
        int maxHeight,
        SKColorType colorType,
        SKAlphaType alphaType)
    {
        var scaleForPixelBudget = Math.Sqrt(
            MaximumPreviewPixels / ((double)sourceWidth * sourceHeight));
        var scale = Math.Min(
            1d,
            Math.Min(
                Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight),
                Math.Min(
                    Math.Min((double)MaximumPreviewDimension / sourceWidth,
                        (double)MaximumPreviewDimension / sourceHeight),
                    scaleForPixelBudget)));
        var width = Math.Max(1, (int)Math.Floor(sourceWidth * scale));
        var height = Math.Max(1, (int)Math.Floor(sourceHeight * scale));
        return new SKImageInfo(width, height, colorType, alphaType);
    }

    private static void ValidateBounds(int maxWidth, int maxHeight)
    {
        if (maxWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxWidth), "Maximum image width must be positive.");
        if (maxHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxHeight), "Maximum image height must be positive.");
    }

    private static string FormatSourceName(string? sourceName) =>
        string.IsNullOrWhiteSpace(sourceName) ? string.Empty : $": {sourceName}";
}
