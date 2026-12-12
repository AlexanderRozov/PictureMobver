using PictureMobver.Core.Models;
using PictureMobver.Application.Imaging;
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
    internal const int MaximumPreviewDimension = ImageDecodeLimits.MaximumImageDimension;
    internal const long MaximumPreviewPixels = 4_194_304;
    internal const long MaximumFullPreviewPixels = ImageDecodeLimits.MaximumDecodedPixels;
    // A 4194x6000 source is about 25.2 MP. Some PNG codecs cannot scale during
    // GetPixels, so allow a bounded native decode for this class of large artwork.
    // The preview itself is still resized to MaximumPreviewPixels before publication.
    private const long MaximumNativeDecodePixels = ImageDecodeLimits.MaximumDecodedPixels;

    // Linear filtering avoids nearest-neighbour artifacts during thumbnail and preview downscaling.
    public static readonly SKSamplingOptions ResizeSampling = new(SKFilterMode.Linear);

    public static SKBitmap DecodeBounded(
        Stream stream,
        int maxWidth,
        int maxHeight,
        string? sourceName = null,
        long maxPixelCount = MaximumPreviewPixels)
    {
        var bitmap = TryDecodeBounded(
            stream, maxWidth, maxHeight, out var result, out _, sourceName,
            maxPixelCount: maxPixelCount);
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
        SKAlphaType alphaType = SKAlphaType.Premul,
        long maxPixelCount = MaximumPreviewPixels)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateBounds(maxWidth, maxHeight);
        if (maxPixelCount <= 0 || maxPixelCount > ImageDecodeLimits.MaximumDecodedPixels)
            throw new ArgumentOutOfRangeException(nameof(maxPixelCount));
        maxWidth = Math.Min(maxWidth, ImageDecodeLimits.MaximumImageDimension);
        maxHeight = Math.Min(maxHeight, ImageDecodeLimits.MaximumImageDimension);

        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException(
                $"Skia could not identify the image format{FormatSourceName(sourceName)}.");

        encodedOrigin = codec.EncodedOrigin;
        var sourceInfo = codec.Info;
        if (sourceInfo.Width <= 0 || sourceInfo.Height <= 0 ||
            sourceInfo.Width > ImageDecodeLimits.MaximumImageDimension ||
            sourceInfo.Height > ImageDecodeLimits.MaximumImageDimension)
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
            alphaType,
            maxPixelCount);

        // Ask the codec for a scale it actually supports. Passing an arbitrary
        // target size to GetPixels causes InvalidScale for codecs with discrete
        // downsampling steps (for example, some JPEG/WebP decoders).
        var desiredScale = Math.Min(
            (double)targetInfo.Width / sourceInfo.Width,
            (double)targetInfo.Height / sourceInfo.Height);
        var supportedSize = codec.GetScaledDimensions((float)desiredScale);

        if (supportedSize.Width <= 0 || supportedSize.Height <= 0)
            throw new InvalidDataException(
                $"The image codec returned invalid scaled dimensions{FormatSourceName(sourceName)}.");

        // A codec may only offer a coarser scale than requested. If that result
        // exceeds the preview memory budget, ask for progressively smaller
        // supported scales instead of attempting an unbounded native decode.
        for (var attempt = 0;
             attempt < 8 &&
             (long)supportedSize.Width * supportedSize.Height > maxPixelCount;
             attempt++)
        {
            var smallerScale = desiredScale * Math.Pow(0.75, attempt + 1);
            var smallerSize = codec.GetScaledDimensions((float)smallerScale);
            if (smallerSize.Width <= 0 || smallerSize.Height <= 0 ||
                (smallerSize.Width == supportedSize.Width && smallerSize.Height == supportedSize.Height))
                break;

            supportedSize = smallerSize;
        }

        if ((long)supportedSize.Width * supportedSize.Height > maxPixelCount)
        {
            // PNG and some other codecs may not provide scaled decoding. Permit
            // a bounded native decode for moderate sources, then resize in memory.
            // Large sources must be rejected rather than allocating an unbounded bitmap.
            var sourcePixels = (long)sourceInfo.Width * sourceInfo.Height;
            if (sourcePixels > MaximumNativeDecodePixels)
            {
                result = SKCodecResult.InvalidScale;
                return null;
            }

            supportedSize = new SKSizeI(sourceInfo.Width, sourceInfo.Height);
        }

        var decodeInfo = new SKImageInfo(
            supportedSize.Width, supportedSize.Height, colorType, alphaType);
        var bitmap = new SKBitmap(decodeInfo);
        try
        {
            var pixelAddress = bitmap.GetPixels();
            if (pixelAddress == IntPtr.Zero)
                throw new InvalidDataException("Skia could not allocate the bounded decode pixel buffer.");

            result = codec.GetPixels(decodeInfo, pixelAddress);
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                bitmap.Dispose();
                return null;
            }

            if (codec.EncodedOrigin != SKEncodedOrigin.TopLeft)
            {
                var oriented = SkiaImageOrientation.Apply(bitmap, codec.EncodedOrigin);
                bitmap.Dispose();
                bitmap = oriented;
            }

            var finalInfo = CreateTargetInfo(
                bitmap.Width, bitmap.Height,
                maxWidth, maxHeight,
                colorType, alphaType, maxPixelCount);

            if (bitmap.Width == finalInfo.Width && bitmap.Height == finalInfo.Height)
                return bitmap;

            var resized = ResizeBitmap(bitmap, finalInfo);
            bitmap.Dispose();
            return resized;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static SKBitmap ResizeBitmap(SKBitmap source, SKImageInfo targetInfo)
    {
        var resized = new SKBitmap(targetInfo);
        try
        {
            using var canvas = new SKCanvas(resized);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(
                source,
                new SKRect(0, 0, targetInfo.Width, targetInfo.Height),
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

    public static SKBitmap ResizeAndNormalize(
        SKBitmap source,
        int maxWidth,
        int maxHeight,
        long maxPixelCount = MaximumPreviewPixels)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateBounds(maxWidth, maxHeight);

        if (source.Width <= 0 || source.Height <= 0)
            throw new InvalidDataException("The source bitmap has invalid dimensions.");

        var targetInfo = CreateTargetInfo(
            source.Width, source.Height, maxWidth, maxHeight,
            SKColorType.Bgra8888, SKAlphaType.Premul, maxPixelCount);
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
        SKAlphaType alphaType,
        long maxPixelCount = MaximumPreviewPixels)
    {
        var scaleForPixelBudget = Math.Sqrt(
            maxPixelCount / ((double)sourceWidth * sourceHeight));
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
