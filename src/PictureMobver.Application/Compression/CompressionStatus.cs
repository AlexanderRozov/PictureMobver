namespace PictureMobver.Application.Compression;

public enum CompressionStatus
{
    Compressed,
    SkippedBelowThreshold,
    SkippedAnimated,
    SkippedUnsupported,
    SkippedNoSavings,
    SkippedExisting,
    Failed
}
