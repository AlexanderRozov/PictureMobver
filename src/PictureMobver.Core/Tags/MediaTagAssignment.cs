namespace PictureMobver.Core.Tags;

public sealed record MediaTagAssignment(
    Guid AssetId,
    Guid TagId,
    TagOrigin Origin,
    string? SourceId,
    string? OriginalTag,
    double? Confidence,
    DateTimeOffset CreatedAtUtc);
