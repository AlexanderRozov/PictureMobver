namespace PictureMobver.Core.Media;

/// <summary>A physical copy of a registered media asset.</summary>
public sealed record MediaLocation(
    Guid Id,
    Guid AssetId,
    string FullPath,
    long FileSize,
    DateTime LastWriteTimeUtc,
    DateTimeOffset IndexedAtUtc,
    bool IsAvailable);
