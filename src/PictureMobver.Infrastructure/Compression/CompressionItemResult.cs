namespace PictureMobver.Infrastructure.Compression;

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
