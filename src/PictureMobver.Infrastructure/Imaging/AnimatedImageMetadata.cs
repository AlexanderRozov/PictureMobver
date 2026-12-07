using SkiaSharp;

namespace PictureMobver.Infrastructure.Imaging;

public sealed record AnimatedImageMetadata(
    int Width,
    int Height,
    string Format,
    int RepetitionCount,
    IReadOnlyList<AnimatedImageFrame> Frames);
