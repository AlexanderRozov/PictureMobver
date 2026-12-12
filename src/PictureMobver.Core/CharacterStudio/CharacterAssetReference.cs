namespace PictureMobver.Core.CharacterStudio;

/// <summary>Validated asset stored relative to its owning character project directory.</summary>
public sealed record CharacterAssetReference(
    string RelativePath,
    string Sha256,
    long SizeBytes,
    string MediaType,
    int Width,
    int Height);
