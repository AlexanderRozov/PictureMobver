namespace PictureMobver.Infrastructure.Compression;

public sealed record CompressionOptions(
    long MinimumFileSizeBytes = 10L * 1024 * 1024,
    int JpegQuality = 85,
    int WebpQuality = 85);
