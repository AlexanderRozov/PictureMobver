using PictureMobver.Application.Compression;
using PictureMobver.Application.Imaging;
using PictureMobver.Infrastructure.Imaging;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Compression;

/// <summary>
/// Creates compressed copies of supported still images. Source files are never modified.
/// </summary>
public sealed class SkiaImageCompressor : IImageCompressor
{
    private const long MaximumDecodedImageBytes = ImageDecodeLimits.MaximumDecodedImageBytes;
    private const int MaximumImageDimension = ImageDecodeLimits.MaximumImageDimension;
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp"
    };

    public bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path));

    public async Task<CompressionItemResult> CompressAsync(
        string sourcePath,
        string outputDirectory,
        CompressionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(options);

        var sourceInfo = new FileInfo(sourcePath);
        if (!sourceInfo.Exists)
            return new CompressionItemResult(sourcePath, null, 0, 0, CompressionStatus.Failed, "Source file does not exist.");

        if (sourceInfo.Length <= options.MinimumFileSizeBytes)
            return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0, CompressionStatus.SkippedBelowThreshold);

        if (!IsSupported(sourcePath))
            return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0, CompressionStatus.SkippedUnsupported);

        return await Task.Run(() => CompressCore(sourcePath, outputDirectory, options, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private static CompressionItemResult CompressCore(
        string sourcePath,
        string outputDirectory,
        CompressionOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sourceInfo = new FileInfo(sourcePath);
        var extension = Path.GetExtension(sourcePath);
        var outputExtension = extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ? ".png" : extension;
        var outputName = Path.GetFileNameWithoutExtension(sourcePath) + ".compressed" + outputExtension;
        var outputPath = Path.Combine(outputDirectory, outputName);
        if (File.Exists(outputPath))
        {
            var existing = new FileInfo(outputPath);
            if (existing.Length < sourceInfo.Length)
            {
                return new CompressionItemResult(
                    sourcePath, outputPath, sourceInfo.Length, existing.Length,
                    CompressionStatus.SkippedExisting, "A compressed copy already exists.");
            }

            outputPath = Path.Combine(outputDirectory,
                Path.GetFileNameWithoutExtension(sourcePath) + ".compressed-" +
                DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + outputExtension);
        }

        var temporaryPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            Directory.CreateDirectory(outputDirectory);
            cancellationToken.ThrowIfCancellationRequested();

            using var codec = SKCodec.Create(sourcePath);
            if (codec is null)
                return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0,
                    CompressionStatus.Failed, "SkiaSharp could not identify this image.");

            if (codec.FrameCount > 1)
                return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0,
                    CompressionStatus.SkippedAnimated, "Animated images are not processed in this version.");

            var imageInfo = codec.Info;
            if (imageInfo.Width <= 0 || imageInfo.Height <= 0 ||
                imageInfo.Width > MaximumImageDimension || imageInfo.Height > MaximumImageDimension)
                return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0,
                    CompressionStatus.SkippedUnsupported, "Image dimensions exceed the 10000px safety limit.");

            var decodedBytes = (long)imageInfo.Width * imageInfo.Height * 4;
            var peakDecodedBytes = codec.EncodedOrigin == SKEncodedOrigin.TopLeft
                ? decodedBytes
                : checked(decodedBytes * 2);
            if (peakDecodedBytes > MaximumDecodedImageBytes)
                return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0,
                    CompressionStatus.SkippedUnsupported, "Image dimensions exceed the 10000px or 128 MiB decoded working-set limit.");

            using var decoded = SKBitmap.Decode(sourcePath);
            if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0)
                return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0,
                    CompressionStatus.Failed, "Image decoding failed.");

            using var oriented = codec.EncodedOrigin == SKEncodedOrigin.TopLeft
                ? null
                : SkiaImageOrientation.Apply(decoded, codec.EncodedOrigin);
            var bitmapToEncode = oriented ?? decoded;
            using var image = SKImage.FromBitmap(bitmapToEncode);
            var format = outputExtension.ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
                ".png" => SKEncodedImageFormat.Png,
                ".webp" => SKEncodedImageFormat.Webp,
                _ => SKEncodedImageFormat.Jpeg
            };
            var quality = format switch
            {
                SKEncodedImageFormat.Jpeg => Math.Clamp(options.JpegQuality, 1, 100),
                SKEncodedImageFormat.Webp => Math.Clamp(options.WebpQuality, 1, 100),
                _ => 100
            };

            using var encoded = image.Encode(format, quality);
            if (encoded is null)
                return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0,
                    CompressionStatus.Failed, "SkiaSharp could not encode the image.");

            cancellationToken.ThrowIfCancellationRequested();
            using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                encoded.SaveTo(output);

            cancellationToken.ThrowIfCancellationRequested();
            var compressedSize = new FileInfo(temporaryPath).Length;
            if (compressedSize >= sourceInfo.Length)
            {
                File.Delete(temporaryPath);
                return new CompressionItemResult(sourcePath, null, sourceInfo.Length, compressedSize,
                    CompressionStatus.SkippedNoSavings, "Compressed data is not smaller than the original.");
            }

            File.Move(temporaryPath, outputPath, overwrite: false);
            return new CompressionItemResult(sourcePath, outputPath, sourceInfo.Length, compressedSize,
                CompressionStatus.Compressed);
        }
        catch (OperationCanceledException)
        {
            TryDelete(temporaryPath);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDelete(temporaryPath);
            return new CompressionItemResult(sourcePath, null, sourceInfo.Length, 0,
                CompressionStatus.Failed, ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // A stale temporary file is safer than touching the original.
        }
        catch (UnauthorizedAccessException)
        {
            // A stale temporary file is safer than touching the original.
        }
    }
}
