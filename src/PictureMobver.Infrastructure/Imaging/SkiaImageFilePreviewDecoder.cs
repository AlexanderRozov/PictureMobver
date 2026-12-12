using PictureMobver.Application.Imaging;
using PictureMobver.Core.Models;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// SkiaSharp implementation of the UI-neutral file preview decoder.
/// </summary>
public sealed class SkiaImageFilePreviewDecoder : IImageFilePreviewDecoder
{
    public async Task<ImagePreview> DecodeFileAsync(
        string path,
        int maxWidth,
        int maxHeight,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await DecodeStreamAsync(stream, maxWidth, maxHeight, path, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ImagePreview> DecodeAsync(
        ReadOnlyMemory<byte> encodedImage,
        int maxWidth,
        int maxHeight,
        CancellationToken cancellationToken = default)
    {
        if (encodedImage.IsEmpty)
            throw new InvalidDataException("The encoded image is empty.");
        cancellationToken.ThrowIfCancellationRequested();

        await using var stream = new MemoryStream(encodedImage.ToArray(), writable: false);
        return await DecodeStreamAsync(stream, maxWidth, maxHeight, "encoded image", cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<ImagePreview> DecodeStreamAsync(
        Stream stream,
        int maxWidth,
        int maxHeight,
        string sourceName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var bitmap = await Task.Run(() =>
            SkiaBitmapDecoder.TryDecodeBounded(
                stream, maxWidth, maxHeight, out var result, out _, sourceName,
                maxPixelCount: SkiaBitmapDecoder.MaximumFullPreviewPixels),
            cancellationToken).ConfigureAwait(false);

        if (bitmap is not null)
            return SkiaBitmapDecoder.ToPreview(bitmap);

        cancellationToken.ThrowIfCancellationRequested();
        // Retry alternate channel order for codecs that reject BGRA output.
        // The retry remains bounded by the same dimension and pixel budgets.
        using var fallbackStream = await ReopenStreamAsync(stream, cancellationToken).ConfigureAwait(false);
        using var fallback = await Task.Run(() =>
            SkiaBitmapDecoder.TryDecodeBounded(
                fallbackStream, maxWidth, maxHeight, out var fallbackResult, out _, sourceName,
                SKColorType.Rgba8888, SKAlphaType.Premul,
                SkiaBitmapDecoder.MaximumFullPreviewPixels)
                ?? throw new InvalidDataException(
                    $"Skia image decode failed ({fallbackResult}) for {sourceName}."),
            cancellationToken).ConfigureAwait(false);
        using var normalized = SkiaBitmapDecoder.ResizeAndNormalize(
            fallback, maxWidth, maxHeight, SkiaBitmapDecoder.MaximumFullPreviewPixels);
        return SkiaBitmapDecoder.ToPreview(normalized);
    }

    private static async Task<Stream> ReopenStreamAsync(Stream stream, CancellationToken cancellationToken)
    {
        // File-backed streams can be rewound; memory streams are also seekable.
        if (!stream.CanSeek)
            throw new InvalidDataException("The image stream must support seeking for the bounded decoder fallback.");
        stream.Position = 0;
        await Task.CompletedTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return stream;
    }
}
