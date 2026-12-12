using PictureMobver.Application.Imaging;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// Reads animated GIF/WebP frames through Skia's codec and converts each frame
/// into a standalone PNG that Avalonia can display.
/// </summary>
public static class AnimatedImageDecoder
{
    private const int MaximumFrameCount = 1000;
    private const long MaximumDecodedFrameBytes = ImageDecodeLimits.MaximumDecodedImageBytes;

    public static AnimatedImageMetadata? TryGetMetadata(byte[] encodedImage) =>
        TryGetMetadata(encodedImage, encodedImage?.Length ?? 0);

    public static AnimatedImageMetadata? TryGetMetadata(byte[] encodedImage, int encodedLength)
    {
        ValidateBuffer(encodedImage, encodedLength);
        if (encodedLength == 0) return null;

        using var codec = CreateCodec(encodedImage, encodedLength);
        return ReadMetadata(codec);
    }

    /// <summary>Inspects animation metadata directly from a file stream without buffering the encoded file.</summary>
    public static AnimatedImageMetadata? TryGetMetadata(Stream encodedStream)
    {
        ArgumentNullException.ThrowIfNull(encodedStream);
        if (!encodedStream.CanRead) throw new ArgumentException("The stream must be readable.", nameof(encodedStream));
        using var codec = SKCodec.Create(encodedStream)
            ?? throw new InvalidDataException("The image format is not supported by the Skia decoder.");
        return ReadMetadata(codec);
    }

    private static AnimatedImageMetadata? ReadMetadata(SKCodec codec)
    {
        var frameCount = codec.FrameCount;
        if (frameCount <= 1) return null;
        if (frameCount > MaximumFrameCount)
            throw new InvalidDataException($"Animated image contains too many frames ({frameCount}).");
        var info = codec.Info;
        ValidateDimensions(info.Width, info.Height);
        var frameInfo = codec.FrameInfo;
        if (frameInfo.Length != frameCount)
            throw new InvalidDataException("The animation frame metadata is incomplete.");
        var frames = frameInfo.Select(frame => new AnimatedImageFrame(
            Math.Clamp(frame.Duration, 20, 10_000), frame.RequiredFrame)).ToArray();
        return new AnimatedImageMetadata(info.Width, info.Height,
            codec.EncodedFormat.ToString(), codec.RepetitionCount, frames);
    }

    public static byte[] DecodeFrameToPng(byte[] encodedImage, int frameIndex) =>
        DecodeFrameToPng(encodedImage, encodedImage?.Length ?? 0, frameIndex);

    public static byte[] DecodeFrameToPng(byte[] encodedImage, int encodedLength, int frameIndex)
    {
        ValidateBuffer(encodedImage, encodedLength);
        if (encodedLength == 0) throw new InvalidDataException("The encoded image is empty.");

        using var codec = CreateCodec(encodedImage, encodedLength);
        if (frameIndex < 0 || frameIndex >= codec.FrameCount)
            throw new ArgumentOutOfRangeException(nameof(frameIndex));

        var sourceInfo = codec.Info;
        ValidateDimensions(sourceInfo.Width, sourceInfo.Height);
        var outputInfo = new SKImageInfo(
            sourceInfo.Width,
            sourceInfo.Height,
            SKColorType.Bgra8888,
            SKAlphaType.Premul);

        using var bitmap = new SKBitmap(outputInfo);
        var decodeResult = codec.GetPixels(
            outputInfo,
            bitmap.GetPixels(),
            bitmap.RowBytes,
            new SKCodecOptions(frameIndex, -1));

        if (decodeResult is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            throw new InvalidDataException($"Could not decode animation frame {frameIndex}: {decodeResult}.");

        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException($"Could not encode animation frame {frameIndex}.");
        return png.ToArray();
    }

    private static SKCodec CreateCodec(byte[] encodedImage, int encodedLength)
    {
        var stream = new MemoryStream(encodedImage, 0, encodedLength, writable: false);
        return SKCodec.Create(stream)
            ?? throw new InvalidDataException("The image format is not supported by the Skia decoder.");
    }

    private static void ValidateBuffer(byte[] encodedImage, int encodedLength)
    {
        ArgumentNullException.ThrowIfNull(encodedImage);
        if (encodedLength < 0 || encodedLength > encodedImage.Length)
            throw new ArgumentOutOfRangeException(nameof(encodedLength));
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 ||
            width > ImageDecodeLimits.MaximumImageDimension ||
            height > ImageDecodeLimits.MaximumImageDimension)
            throw new InvalidDataException($"Image dimensions exceed the {ImageDecodeLimits.MaximumImageDimension} × {ImageDecodeLimits.MaximumImageDimension} pixel limit.");

        var decodedBytes = (long)width * height * 4;
        if (decodedBytes > MaximumDecodedFrameBytes)
            throw new InvalidDataException(
                $"An animation frame would require {decodedBytes / 1024d / 1024d:N0} MB of decoded memory; the limit is 128 MB.");
    }
}
