namespace PictureMobver.Infrastructure.Compression;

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
