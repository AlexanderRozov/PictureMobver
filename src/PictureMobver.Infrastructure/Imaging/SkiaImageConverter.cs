using System.Security.Cryptography;
using PictureMobver.Application.Imaging;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

public enum ImageConversionFormat
{
    Png,
    Jpeg,
    WebP
}

public sealed record ImageConversionResult(byte[] Bytes, string Sha256);

/// <summary>
/// Converts a still image into another encoded format without modifying its source.
/// The decoded working bitmap budget is independent from the smaller preview budget.
/// </summary>
public sealed class SkiaImageConverter : IImageConverter
{
    public const long MaximumDecodedWorkingBytes = 128L * 1024 * 1024;
    public const int MaximumImageDimension = 32_768;

    public Task<ImageConversionResult> ConvertAsync(
        string sourcePath,
        ImageConversionFormat format,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        return Task.Run(
            () => ConvertCore(sourcePath, format, cancellationToken),
            cancellationToken);
    }

    private static ImageConversionResult ConvertCore(
        string sourcePath,
        ImageConversionFormat format,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var codec = SKCodec.Create(sourcePath)
            ?? throw new InvalidDataException("The loaded image cannot be decoded for conversion.");

        if (codec.FrameCount > 1)
            throw new InvalidDataException("Animated images cannot be converted through the still-image path.");

        var sourceInfo = codec.Info;
        if (sourceInfo.Width <= 0 || sourceInfo.Height <= 0 ||
            sourceInfo.Width > MaximumImageDimension || sourceInfo.Height > MaximumImageDimension)
            throw new InvalidDataException("Image dimensions exceed the export safety limit.");

        var sourceBytes = checked((long)sourceInfo.Width * sourceInfo.Height * 4);
        var orientationRequiresCopy = codec.EncodedOrigin != SKEncodedOrigin.TopLeft;
        var peakBitmapBytes = orientationRequiresCopy
            ? checked(sourceBytes * 2)
            : sourceBytes;
        if (peakBitmapBytes > MaximumDecodedWorkingBytes)
            throw new InvalidDataException(
                $"Image exceeds the {MaximumDecodedWorkingBytes / 1024 / 1024} MiB decoded export memory limit.");

        cancellationToken.ThrowIfCancellationRequested();

        using var decoded = new SKBitmap(new SKImageInfo(
            sourceInfo.Width, sourceInfo.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var pixels = decoded.GetPixels();
        if (pixels == IntPtr.Zero)
            throw new InvalidDataException("Skia could not allocate the export pixel buffer.");

        var decodeResult = codec.GetPixels(decoded.Info, pixels);
        if (decodeResult is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new InvalidDataException($"Image decoding failed: {decodeResult}.");

        cancellationToken.ThrowIfCancellationRequested();

        using var oriented = orientationRequiresCopy
            ? SkiaImageOrientation.Apply(decoded, codec.EncodedOrigin)
            : null;
        var bitmapToEncode = oriented ?? decoded;

        cancellationToken.ThrowIfCancellationRequested();
        using var image = SKImage.FromBitmap(bitmapToEncode);
        var encodedFormat = format switch
        {
            ImageConversionFormat.Png => SKEncodedImageFormat.Png,
            ImageConversionFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            ImageConversionFormat.WebP => SKEncodedImageFormat.Webp,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported output format.")
        };
        var quality = format == ImageConversionFormat.Jpeg ? 95 : 100;

        using var encoded = image.Encode(encodedFormat, quality)
            ?? throw new InvalidDataException($"Skia could not encode the image as {format}.");

        cancellationToken.ThrowIfCancellationRequested();
        var bytes = encoded.ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        return new ImageConversionResult(bytes, hash);
    }

    public Task<Application.Imaging.ImageConversionResult> ConvertAsync(string sourcePath, ImageConversionFormat format, CancellationToken cancellationToken = default)
    {
      
    }
}
