namespace PictureMobver.Application.Imaging;

/// <summary>
/// Application-wide safety policy for encoded image dimensions and decoded pixel memory.
/// Imaging backends must enforce these limits before allocating native pixel buffers.
/// </summary>
public static class ImageDecodeLimits
{
    public const int MaximumImageDimension = 10_000;
    public const long MaximumDecodedImageBytes = 128L * 1024 * 1024;
    public const long MaximumDecodedPixels = MaximumDecodedImageBytes / 4;
}
