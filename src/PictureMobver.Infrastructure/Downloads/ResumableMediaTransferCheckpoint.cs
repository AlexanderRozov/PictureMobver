namespace PictureMobver.Infrastructure.Downloads;

internal sealed record ResumableMediaTransferCheckpoint(
    string SourceId,
    long PostId,
    string Url,
    string? EntityTag,
    DateTimeOffset? LastModified,
    long? TotalLength);
