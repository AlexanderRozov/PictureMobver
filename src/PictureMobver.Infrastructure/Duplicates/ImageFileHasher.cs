using PictureMobver.Core.Duplicates;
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
    private const int MaximumImageDimension = 32_768;
    private const long MaximumDecodedPixels = 100_000_000;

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
                width > MaximumImageDimension || height > MaximumImageDimension ||
                (long)width * height > MaximumDecodedPixels)
                throw new InvalidDataException($"Image dimensions are outside the supported limit ({width}x{height}).");

            isAnimated = codec.FrameCount > 1;
        }

        var displayWidth = width;
        var displayHeight = height;
        if (!isAnimated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var decoded = SKBitmap.Decode(fullPath)
                ?? throw new InvalidDataException("Skia could not decode the image.");
            using var oriented = ApplyOrientation(decoded, encodedOrigin);
            using var normalized = Normalize(oriented);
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

        // Width/height remain the encoded pixel dimensions in the index. Orientation
        // affects only the pixel matrix used for perceptual hashes.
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
    /// Returns a new bitmap with EXIF orientation applied. The caller owns the result.
    /// EXIF values 5-8 transpose the image and therefore swap output dimensions.
    /// </summary>
    public static SKBitmap ApplyOrientation(SKBitmap source, SKEncodedOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(source);
        var swapsDimensions = origin is SKEncodedOrigin.LeftTop or
            SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var outputWidth = swapsDimensions ? source.Height : source.Width;
        var outputHeight = swapsDimensions ? source.Width : source.Height;
        var result = new SKBitmap(new SKImageInfo(
            outputWidth, outputHeight, SKColorType.Bgra8888, SKAlphaType.Premul));

        for (var y = 0; y < source.Height; y++)
            for (var x = 0; x < source.Width; x++)
            {
                var (targetX, targetY) = origin switch
                {
                    SKEncodedOrigin.TopLeft => (x, y),                         // 1
                    SKEncodedOrigin.TopRight => (source.Width - 1 - x, y),    // 2
                    SKEncodedOrigin.BottomRight => (source.Width - 1 - x, source.Height - 1 - y), // 3
                    SKEncodedOrigin.BottomLeft => (x, source.Height - 1 - y), // 4
                    SKEncodedOrigin.LeftTop => (y, x),                        // 5
                    SKEncodedOrigin.RightTop => (source.Height - 1 - y, x),  // 6
                    SKEncodedOrigin.RightBottom => (source.Height - 1 - y, source.Width - 1 - x), // 7
                    SKEncodedOrigin.LeftBottom => (y, source.Width - 1 - x), // 8
                    _ => (x, y)
                };
                result.SetPixel(targetX, targetY, source.GetPixel(x, y));
            }

        return result;
    }

    private static SKBitmap Normalize(SKBitmap source)
    {
        var result = new SKBitmap(new SKImageInfo(
            DctInputSize, DctInputSize, SKColorType.Bgra8888, SKAlphaType.Premul));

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
        canvas.DrawBitmap(source, new SKRect(left, top, left + width, top + height));
        canvas.Flush();
        return result;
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
