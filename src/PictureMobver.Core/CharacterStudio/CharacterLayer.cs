namespace PictureMobver.Core.CharacterStudio;

/// <summary>Editable layer metadata; image content is referenced by a content hash and relative path.</summary>
public sealed record CharacterLayer(
    Guid Id,
    string Name,
    CharacterLayerRole Role,
    int ZIndex,
    bool IsVisible,
    double Opacity,
    CharacterAssetReference Asset);
