using PictureMobver.Infrastructure.Duplicates;
using SkiaSharp;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ImageFileHasherTests
{
    [Fact]
    public async Task HashAsync_StaticImage_ProducesShaAndPerceptualHashes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"duplicate-hasher-{Guid.NewGuid():N}.png");
        try
        {
            using var bitmap = new SKBitmap(new SKImageInfo(64, 48, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = SKColors.DarkBlue };
                canvas.DrawRect(new SKRect(8, 8, 52, 40), paint);
                canvas.Flush();
            }

            using (var image = SKImage.FromBitmap(bitmap))
            using (var encoded = image.Encode(SKEncodedImageFormat.Png, 100))
                await File.WriteAllBytesAsync(path, encoded.ToArray());

            var result = await new ImageFileHasher().HashAsync(path);

            Assert.Equal(64, result.Sha256.Length);
            Assert.NotNull(result.PHash);
            Assert.NotNull(result.DHash);
            Assert.False(result.IsAnimated);
            Assert.Equal(64, result.Width);
            Assert.Equal(48, result.Height);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(SKEncodedOrigin.TopLeft, 2, 3, 0, 0)]
    [InlineData(SKEncodedOrigin.TopRight, 2, 3, 1, 0)]
    [InlineData(SKEncodedOrigin.BottomRight, 2, 3, 1, 2)]
    [InlineData(SKEncodedOrigin.BottomLeft, 2, 3, 0, 2)]
    [InlineData(SKEncodedOrigin.LeftTop, 3, 2, 0, 0)]
    [InlineData(SKEncodedOrigin.RightTop, 3, 2, 2, 0)]
    [InlineData(SKEncodedOrigin.RightBottom, 3, 2, 2, 1)]
    [InlineData(SKEncodedOrigin.LeftBottom, 3, 2, 0, 1)]
    public void ApplyOrientation_MapsTopLeftPixelAccordingToExif(
        SKEncodedOrigin origin, int expectedWidth, int expectedHeight, int expectedX, int expectedY)
    {
        using var source = new SKBitmap(new SKImageInfo(2, 3, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.Erase(SKColors.Black);
        source.SetPixel(0, 0, SKColors.Red);

        using var oriented = ImageFileHasher.ApplyOrientation(source, origin);

        Assert.Equal(expectedWidth, oriented.Width);
        Assert.Equal(expectedHeight, oriented.Height);
        Assert.Equal(SKColors.Red, oriented.GetPixel(expectedX, expectedY));
    }

    [Fact]
    public void ApplyOrientation_RightTop_RotatesClockwiseAndSwapsDimensions()
    {
        using var source = new SKBitmap(new SKImageInfo(2, 3, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.SetPixel(0, 0, SKColors.Red);
        source.SetPixel(1, 0, SKColors.Green);
        source.SetPixel(0, 1, SKColors.Blue);
        source.SetPixel(1, 1, SKColors.Yellow);
        source.SetPixel(0, 2, SKColors.Magenta);
        source.SetPixel(1, 2, SKColors.Cyan);

        using var oriented = ImageFileHasher.ApplyOrientation(source, SKEncodedOrigin.RightTop);

        Assert.Equal(3, oriented.Width);
        Assert.Equal(2, oriented.Height);
        Assert.Equal(SKColors.Magenta, oriented.GetPixel(0, 0));
        Assert.Equal(SKColors.Blue, oriented.GetPixel(1, 0));
        Assert.Equal(SKColors.Red, oriented.GetPixel(2, 0));
        Assert.Equal(SKColors.Cyan, oriented.GetPixel(0, 1));
        Assert.Equal(SKColors.Yellow, oriented.GetPixel(1, 1));
        Assert.Equal(SKColors.Green, oriented.GetPixel(2, 1));
    }

    [Fact]
    public async Task HashAsync_ExifRotatedJpeg_MatchesPhysicallyRotatedPixels()
    {
        var exifPath = Path.Combine(Path.GetTempPath(), $"duplicate-exif-{Guid.NewGuid():N}.jpg");
        var rotatedPath = Path.Combine(Path.GetTempPath(), $"duplicate-rotated-{Guid.NewGuid():N}.jpg");
        try
        {
            using var source = new SKBitmap(new SKImageInfo(80, 48, SKColorType.Bgra8888, SKAlphaType.Premul));
            for (var y = 0; y < source.Height; y++)
                for (var x = 0; x < source.Width; x++)
                {
                    source.SetPixel(x, y, new SKColor(
                        (byte)(x * 3),
                        (byte)(y * 5),
                        (byte)((x * 7 + y * 11) % 256)));
                }
            using (var canvas = new SKCanvas(source))
            using (var paint = new SKPaint { Color = SKColors.Black })
            {
                canvas.DrawRect(new SKRect(8, 7, 24, 19), paint);
                canvas.Flush();
            }

            var sourceJpeg = EncodeJpeg(source);
            await File.WriteAllBytesAsync(exifPath, AddExifOrientation(sourceJpeg, 6));

            using var physicallyRotated = ImageFileHasher.ApplyOrientation(source, SKEncodedOrigin.RightTop);
            await File.WriteAllBytesAsync(rotatedPath, EncodeJpeg(physicallyRotated));

            var hasher = new ImageFileHasher();
            var exifHash = await hasher.HashAsync(exifPath);
            var rotatedHash = await hasher.HashAsync(rotatedPath);

            Assert.Equal(48, exifHash.Width);
            Assert.Equal(80, exifHash.Height);
            Assert.InRange(DuplicateMatcher.HammingDistance(exifHash.PHash!.Value, rotatedHash.PHash!.Value), 0, 8);
            Assert.InRange(DuplicateMatcher.HammingDistance(exifHash.DHash!.Value, rotatedHash.DHash!.Value), 0, 10);
        }
        finally
        {
            if (File.Exists(exifPath)) File.Delete(exifPath);
            if (File.Exists(rotatedPath)) File.Delete(rotatedPath);
        }
    }

    [Theory]
    [InlineData(SKEncodedOrigin.TopLeft, "AB", "CD", "EF")]
    [InlineData(SKEncodedOrigin.TopRight, "BA", "DC", "FE")]
    [InlineData(SKEncodedOrigin.BottomRight, "FE", "DC", "BA")]
    [InlineData(SKEncodedOrigin.BottomLeft, "EF", "CD", "AB")]
    [InlineData(SKEncodedOrigin.LeftTop, "ACE", "BDF", null)]
    [InlineData(SKEncodedOrigin.RightTop, "ECA", "FDB", null)]
    [InlineData(SKEncodedOrigin.RightBottom, "FDB", "ECA", null)]
    [InlineData(SKEncodedOrigin.LeftBottom, "BDF", "ACE", null)]
    public void ApplyOrientation_TransformsEveryPixelForAllExifValues(
        SKEncodedOrigin origin, string firstRow, string secondRow, string? thirdRow = null)
    {
        var colors = new Dictionary<char, SKColor>
        {
            ['A'] = SKColors.Red,
            ['B'] = SKColors.Green,
            ['C'] = SKColors.Blue,
            ['D'] = SKColors.Yellow,
            ['E'] = SKColors.Magenta,
            ['F'] = SKColors.Cyan
        };
        using var source = new SKBitmap(new SKImageInfo(2, 3, SKColorType.Bgra8888, SKAlphaType.Premul));
        var rows = new[] { "AB", "CD", "EF" };
        for (var y = 0; y < rows.Length; y++)
            for (var x = 0; x < rows[y].Length; x++)
                source.SetPixel(x, y, colors[rows[y][x]]);

        using var oriented = ImageFileHasher.ApplyOrientation(source, origin);
        var expectedRows = thirdRow is null
            ? new[] { firstRow, secondRow }
            : new[] { firstRow, secondRow, thirdRow };

        Assert.Equal(expectedRows[0].Length, oriented.Width);
        Assert.Equal(expectedRows.Length, oriented.Height);
        for (var y = 0; y < expectedRows.Length; y++)
            for (var x = 0; x < expectedRows[y].Length; x++)
                Assert.Equal(colors[expectedRows[y][x]], oriented.GetPixel(x, y));
    }

    private static byte[] EncodeJpeg(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        return encoded.ToArray();
    }

    private static byte[] AddExifOrientation(byte[] jpeg, ushort orientation)
    {
        // Minimal big-endian EXIF/TIFF APP1 segment with one Orientation tag (0x0112).
        var payload = Convert.FromHexString("4578696600004D4D002A00000008000101120003000000010000000000000000");
        payload[24] = (byte)(orientation >> 8);
        payload[25] = (byte)orientation;

        var segmentLength = payload.Length + 2;
        var result = new byte[jpeg.Length + payload.Length + 4];
        result[0] = jpeg[0];
        result[1] = jpeg[1];
        result[2] = 0xFF;
        result[3] = 0xE1;
        result[4] = (byte)(segmentLength >> 8);
        result[5] = (byte)segmentLength;
        Buffer.BlockCopy(payload, 0, result, 6, payload.Length);
        Buffer.BlockCopy(jpeg, 2, result, 6 + payload.Length, jpeg.Length - 2);
        return result;
    }

}
