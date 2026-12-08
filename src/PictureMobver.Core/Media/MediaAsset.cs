namespace PictureMobver.Core.Media;

/// <summary>
/// Logical identity of an image payload. Physical file paths are tracked separately
/// by <see cref="MediaLocation"/>.
/// </summary>
public sealed record MediaAsset(
    Guid Id,
    string Sha256,
    string? PixelHash,
    ulong? PHash,
    ulong? DHash,
    bool IsAnimated,
    int Width,
    int Height,
    string Format,
    long FileSize,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastVerifiedAtUtc);
