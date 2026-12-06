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

public sealed record CompressionOptions(
    long MinimumFileSizeBytes = 10L * 1024 * 1024,
    int JpegQuality = 85,
    int WebpQuality = 85);

public sealed record CompressionItemResult(
    string SourcePath,
    string? OutputPath,
    long OriginalSizeBytes,
    long CompressedSizeBytes,
    CompressionStatus Status,
    string? Message = null)
{
    public long SavedBytes => Status == CompressionStatus.Compressed ? Math.Max(0, OriginalSizeBytes - CompressedSizeBytes) : 0;
    public double SavedPercent => OriginalSizeBytes <= 0
        ? 0
        : SavedBytes * 100d / OriginalSizeBytes;
}

