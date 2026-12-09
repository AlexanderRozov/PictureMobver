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

        var swapsDimensions = origin is SKEncodedOrigin.LeftTop or
            SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var outputWidth = swapsDimensions ? source.Height : source.Width;
        var outputHeight = swapsDimensions ? source.Width : source.Height;
        var result = new SKBitmap(new SKImageInfo(
            outputWidth, outputHeight, SKColorType.Bgra8888, SKAlphaType.Premul));

        try
        {
            for (var y = 0; y < source.Height; y++)
            {
                for (var x = 0; x < source.Width; x++)
                {
                    var (targetX, targetY) = origin switch
                    {
                        SKEncodedOrigin.TopLeft => (x, y), // 1
                        SKEncodedOrigin.TopRight => (source.Width - 1 - x, y), // 2
                        SKEncodedOrigin.BottomRight => (source.Width - 1 - x, source.Height - 1 - y), // 3
                        SKEncodedOrigin.BottomLeft => (x, source.Height - 1 - y), // 4
                        SKEncodedOrigin.LeftTop => (y, x), // 5
                        SKEncodedOrigin.RightTop => (source.Height - 1 - y, x), // 6
                        SKEncodedOrigin.RightBottom => (source.Height - 1 - y, source.Width - 1 - x), // 7
                        SKEncodedOrigin.LeftBottom => (y, source.Width - 1 - x), // 8
                        _ => (x, y)
                    };

                    result.SetPixel(targetX, targetY, source.GetPixel(x, y));
                }
            }

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }
}
