namespace PictureMobver.Core.CharacterStudio;

/// <summary>Versioned, portable local Character Studio project manifest.</summary>
public sealed record CharacterProject(
    int SchemaVersion,
    Guid Id,
    string Name,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    CharacterCanvas Canvas,
    CharacterAssetReference Source,
    IReadOnlyList<CharacterLayer> Layers);
