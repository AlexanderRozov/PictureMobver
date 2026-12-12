namespace PictureMobver.Application.Imaging;

/// <summary>Decodes bounded animated-image metadata and individual frames.</summary>
public interface IAnimatedImageDecoder
{
    AnimatedImageMetadata? TryGetMetadata(Stream encodedStream);
    byte[] DecodeFrameToPng(byte[] encodedImage, int encodedLength, int frameIndex);
}

public sealed record AnimatedImageFrame(int DurationMilliseconds, int RequiredFrame);

public sealed record AnimatedImageMetadata(
    int Width,
    int Height,
    string Format,
    int RepetitionCount,
    IReadOnlyList<AnimatedImageFrame> Frames);
