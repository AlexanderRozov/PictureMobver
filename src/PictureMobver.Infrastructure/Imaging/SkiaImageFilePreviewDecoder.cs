using PictureMobver.Application.Imaging;
using PictureMobver.Core.Models;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// SkiaSharp implementation of the UI-neutral file preview decoder.
/// Each decode attempt gets its own stream because SKCodec owns its stream wrapper.
/// </summary>
public sealed class SkiaImageFilePreviewDecoder : IImageFilePreviewDecoder
{
    public Task<ImagePreview> DecodeFileAsync(
        string path,
        int maxWidth,
        int maxHeight,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        return DecodeAsync(
            () => new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan),
            maxWidth,
            maxHeight,
            path,
            cancellationToken);
    }

    public Task<ImagePreview> DecodeAsync(
        ReadOnlyMemory<byte> encodedImage,
        int maxWidth,
        int maxHeight,
        CancellationToken cancellationToken = default)
    {
        if (encodedImage.IsEmpty)
            throw new InvalidDataException("The encoded image is empty.");
        cancellationToken.ThrowIfCancellationRequested();

        var ownedBytes = encodedImage.ToArray();
        return DecodeAsync(
            () => new MemoryStream(ownedBytes, writable: false),
            maxWidth,
            maxHeight,
            "encoded image",
            cancellationToken);
    }

    private static async Task<ImagePreview> DecodeAsync(
        Func<Stream> openStream,
        int maxWidth,
        int maxHeight,
        string sourceName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var firstResult = SKCodecResult.Success;
        using var bitmap = await Task.Run(() =>
        {
            using var stream = openStream();
            return SkiaBitmapDecoder.TryDecodeBounded(
                stream, maxWidth, maxHeight, out firstResult, out _, sourceName,
                maxPixelCount: SkiaBitmapDecoder.MaximumFullPreviewPixels);
        }, cancellationToken).ConfigureAwait(false);

        if (bitmap is not null)
            return SkiaBitmapDecoder.ToPreview(bitmap);

        cancellationToken.ThrowIfCancellationRequested();

        // Retry alternate channel order for codecs that reject BGRA output.
        // The retry remains bounded by the same dimension and pixel budgets.
        using var fallback = await Task.Run(() =>
        {
            using var stream = openStream();
            return SkiaBitmapDecoder.TryDecodeBounded(
                stream, maxWidth, maxHeight, out var fallbackResult, out _, sourceName,
                SKColorType.Rgba8888, SKAlphaType.Premul,
                SkiaBitmapDecoder.MaximumFullPreviewPixels)
                ?? throw new InvalidDataException(
                    $"Skia image decode failed ({firstResult}); RGBA fallback returned {fallbackResult} for {sourceName}.");
        }, cancellationToken).ConfigureAwait(false);

        using var normalized = SkiaBitmapDecoder.ResizeAndNormalize(
            fallback, maxWidth, maxHeight, SkiaBitmapDecoder.MaximumFullPreviewPixels);
        return SkiaBitmapDecoder.ToPreview(normalized);
    }
}
