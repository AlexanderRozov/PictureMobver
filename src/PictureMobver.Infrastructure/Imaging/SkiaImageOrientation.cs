using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>
/// Applies the eight EXIF orientation transforms to a decoded bitmap.
/// The returned bitmap is caller-owned; the source is never modified.
/// </summary>
internal static class SkiaImageOrientation
{
    public static SKBitmap Apply(SKBitmap source, SKEncodedOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Width <= 0 || source.Height <= 0)
            throw new ArgumentException("The source bitmap must have positive dimensions.", nameof(source));

        var width = source.Width;
        var height = source.Height;
        var swapsDimensions = origin is SKEncodedOrigin.LeftTop or
            SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        var outputWidth = swapsDimensions ? height : width;
        var outputHeight = swapsDimensions ? width : height;

        var result = new SKBitmap(new SKImageInfo(
            outputWidth, outputHeight, SKColorType.Bgra8888, SKAlphaType.Premul));

        try
        {
            // EXIF transforms are integer translations/reflections/rotations.
            // Drawing the source once avoids per-pixel GetPixel/SetPixel calls
            // and the SKCanvas allocation performed by SetPixel.
            var matrix = CreateTransform(origin, width, height);
            using var canvas = new SKCanvas(result);
            canvas.Clear(SKColors.Transparent);
            canvas.SetMatrix(matrix);
            canvas.DrawBitmap(source, 0, 0);
            canvas.Flush();

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static SKMatrix CreateTransform(SKEncodedOrigin origin, int width, int height)
    {
        // x' = ScaleX*x + SkewX*y + TransX
        // y' = SkewY*x + ScaleY*y + TransY
        return origin switch
        {
            SKEncodedOrigin.TopLeft => SKMatrix.CreateAll(
                1, 0, 0,
                0, 1, 0,
                0, 0, 1),

            SKEncodedOrigin.TopRight => SKMatrix.CreateAll(
                -1, 0, width,
                0, 1, 0,
                0, 0, 1),

            SKEncodedOrigin.BottomRight => SKMatrix.CreateAll(
                -1, 0, width,
                0, -1, height,
                0, 0, 1),

            SKEncodedOrigin.BottomLeft => SKMatrix.CreateAll(
                1, 0, 0,
                0, -1, height,
                0, 0, 1),

            SKEncodedOrigin.LeftTop => SKMatrix.CreateAll(
                0, 1, 0,
                1, 0, 0,
                0, 0, 1),

            SKEncodedOrigin.RightTop => SKMatrix.CreateAll(
                0, -1, height,
                1, 0, 0,
                0, 0, 1),

            SKEncodedOrigin.RightBottom => SKMatrix.CreateAll(
                0, -1, height,
                -1, 0, width,
                0, 0, 1),

            SKEncodedOrigin.LeftBottom => SKMatrix.CreateAll(
                0, 1, 0,
                -1, 0, width,
                0, 0, 1),

            _ => SKMatrix.CreateIdentity()
        };
    }
}
