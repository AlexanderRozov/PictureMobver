namespace PictureMobver.Application.CharacterStudio;

/// <summary>In-memory asset supplied to a generation operation; callers retain ownership of the source buffer.</summary>
public sealed record CharacterGenerationAssetInput(
    string InputId,
    string FileName,
    string MediaType,
    ReadOnlyMemory<byte> Content);
