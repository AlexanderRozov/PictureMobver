namespace PictureMobver.Core.Models;

/// <summary>Stable identity and source metadata for an image, independent of its storage provider.</summary>
public sealed record ImageAsset(
    string Id,
    string SourceId,
    string DisplayName,
    string ContentType,
    long? SizeBytes,
    DateTimeOffset? LastModified,
    string? LocalPath = null);
