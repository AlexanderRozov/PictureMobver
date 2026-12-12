namespace PictureMobver.Infrastructure.Imaging;

/// <summary>Central safety limits shared by all Skia image decode pipelines.</summary>
internal static class ImageDecodeLimits
{
    public const int MaximumImageDimension = 10_000;
    public const long MaximumDecodedImageBytes = 128L * 1024 * 1024;
    public const long MaximumDecodedPixels = MaximumDecodedImageBytes / 4;
}
