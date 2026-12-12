using PictureMobver.Application.Imaging;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>Adapts the Skia animation decoder to the application contract.</summary>
public sealed class SkiaAnimatedImageDecoderAdapter : IAnimatedImageDecoder
{
    public AnimatedImageMetadata? TryGetMetadata(Stream encodedStream) =>
        AnimatedImageDecoder.TryGetMetadata(encodedStream);

    public byte[] DecodeFrameToPng(byte[] encodedImage, int encodedLength, int frameIndex) =>
        AnimatedImageDecoder.DecodeFrameToPng(encodedImage, encodedLength, frameIndex);
}
