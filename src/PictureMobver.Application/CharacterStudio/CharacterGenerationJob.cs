namespace PictureMobver.Application.CharacterStudio;

/// <summary>Immutable snapshot of a generation job.</summary>
public sealed record CharacterGenerationJob(
    string Id,
    CharacterGenerationJobState State,
    double? Progress = null,
    string? Message = null,
    IReadOnlyList<CharacterGenerationOutput>? Outputs = null);
