namespace PictureMobver.Infrastructure.Downloads;

public sealed record GalleryDownloadOutcome(
    string SourceId,
    long PostId,
    int MediaIndex,
    GalleryDownloadOutcomeStatus Status,
    string? FilePath,
    long? ByteLength,
    string? Sha256,
    DateTimeOffset CheckedAtUtc,
    string? Error);
