using PictureMobver.Core.Duplicates;
using PictureMobver.Application.Imaging;
using PictureMobver.Infrastructure.Imaging;
using SkiaSharp;
using System.Security.Cryptography;

namespace PictureMobver.Infrastructure.Duplicates;

/// <summary>
/// Computes a byte-exact SHA-256 and, for static images, perceptual hashes.
/// EXIF orientation is applied before perceptual hashing. Animated GIF/WebP files
/// intentionally receive SHA-256 only.
/// </summary>
public sealed class ImageFileHasher
{
    private const int DctInputSize = 32;

    public async Task<DuplicateFileRecord> HashAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        var before = new FileInfo(fullPath);
        if (!before.Exists)
            throw new FileNotFoundException("Image file no longer exists.", fullPath);

        var lengthBefore = before.Length;
        var lastWriteBefore = before.LastWriteTimeUtc;

        string sha256;
        await using (var hashStream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 128 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            var hash = await SHA256.HashDataAsync(hashStream, cancellationToken).ConfigureAwait(false);
            sha256 = Convert.ToHexString(hash);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var isAnimated = false;
        var encodedOrigin = SKEncodedOrigin.TopLeft;
        ulong? pHash = null;
        ulong? dHash = null;
        var width = 0;
        var height = 0;
        var format = Path.GetExtension(fullPath).TrimStart('.').ToUpperInvariant();

        await using (var imageStream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan))
        using (var codec = SKCodec.Create(imageStream))
        {
            if (codec is null)
                throw new InvalidDataException("The file is not a supported image.");

            width = codec.Info.Width;
            height = codec.Info.Height;
            format = codec.EncodedFormat.ToString().ToUpperInvariant();
            encodedOrigin = codec.EncodedOrigin;

            if (width <= 0 || height <= 0 ||
                width > ImageDecodeLimits.MaximumImageDimension || height > ImageDecodeLimits.MaximumImageDimension ||
                (long)width * height > ImageDecodeLimits.MaximumDecodedPixels)
                throw new InvalidDataException($"Image dimensions are outside the supported limit ({width}x{height}).");

            isAnimated = codec.FrameCount > 1;
        }

        var displayWidth = width;
        var displayHeight = height;
        if (!isAnimated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var hashImageStream = new FileStream(
                fullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 64 * 1024,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var decoded = SkiaBitmapDecoder.DecodeBounded(
                hashImageStream, DctInputSize, DctInputSize, fullPath);
            using var normalized = Normalize(decoded);
            pHash = ComputePHash(normalized);
            dHash = ComputeDHash(normalized);

            if (encodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
                SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom)
                (displayWidth, displayHeight) = (height, width);
        }

        var after = new FileInfo(fullPath);
        if (!after.Exists ||
            after.Length != lengthBefore ||
            after.LastWriteTimeUtc != lastWriteBefore)
            throw new IOException("The file changed while it was being hashed. Run the scan again.");

        // Store display dimensions: EXIF orientations 5-8 swap width and height.
        return new DuplicateFileRecord(
            fullPath,
            lengthBefore,
            lastWriteBefore,
            sha256,
            pHash,
            dHash,
            isAnimated,
            displayWidth,
            displayHeight,
            format);
    }

    /// <summary>
    /// Compatibility entry point for callers that need to apply EXIF orientation.
    /// The shared implementation lives in the Imaging namespace.
    /// </summary>
    public static SKBitmap ApplyOrientation(SKBitmap source, SKEncodedOrigin origin) =>
        SkiaImageOrientation.Apply(source, origin);

    private static SKBitmap Normalize(SKBitmap source)
    {
        var result = new SKBitmap(new SKImageInfo(
            DctInputSize, DctInputSize, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Clear(SKColors.White);

            // Preserve the original aspect ratio. Stretching would make portrait and
            // landscape variants of the same image produce unnecessarily different hashes.
            var scale = Math.Min(
                (double)DctInputSize / source.Width,
                (double)DctInputSize / source.Height);
            var width = (float)(source.Width * scale);
            var height = (float)(source.Height * scale);
            var left = (DctInputSize - width) / 2f;
            var top = (DctInputSize - height) / 2f;
            canvas.DrawBitmap(
                source,
                new SKRect(left, top, left + width, top + height),
                SKSamplingOptions.Default);
            canvas.Flush();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static ulong ComputeDHash(SKBitmap bitmap)
    {
        ulong hash = 0;
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
            {
                var sampleY = y * (DctInputSize - 1) / 7;
                var leftX = x * (DctInputSize - 1) / 8;
                var rightX = (x + 1) * (DctInputSize - 1) / 8;
                var left = Luminance(bitmap.GetPixel(leftX, sampleY));
                var right = Luminance(bitmap.GetPixel(rightX, sampleY));
                if (left > right)
                    hash |= 1UL << (y * 8 + x);
            }

        return hash;
    }

    private static ulong ComputePHash(SKBitmap bitmap)
    {
        var samples = new double[DctInputSize, DctInputSize];
        for (var y = 0; y < DctInputSize; y++)
            for (var x = 0; x < DctInputSize; x++)
                samples[y, x] = Luminance(bitmap.GetPixel(x, y));

        var coefficients = new double[8 * 8 - 1];
        var index = 0;
        for (var v = 0; v < 8; v++)
            for (var u = 0; u < 8; u++)
            {
                if (u == 0 && v == 0) continue;

                double sum = 0;
                for (var y = 0; y < DctInputSize; y++)
                    for (var x = 0; x < DctInputSize; x++)
                    {
                        sum += samples[y, x] *
                               Math.Cos((2 * x + 1) * u * Math.PI / (2 * DctInputSize)) *
                               Math.Cos((2 * y + 1) * v * Math.PI / (2 * DctInputSize));
                    }

                coefficients[index++] = sum;
            }

        var ordered = coefficients.Order().ToArray();
        var median = ordered[ordered.Length / 2];
        ulong hash = 0;
        for (var i = 0; i < coefficients.Length; i++)
            if (coefficients[i] > median)
                hash |= 1UL << i;

        return hash;
    }

    private static int Luminance(SKColor color) =>
        (299 * color.Red + 587 * color.Green + 114 * color.Blue) / 1000;
}
