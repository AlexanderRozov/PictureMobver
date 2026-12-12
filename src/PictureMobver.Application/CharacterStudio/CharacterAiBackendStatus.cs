namespace PictureMobver.Application.CharacterStudio;

/// <summary>Connection snapshot for a configured AI backend.</summary>
public sealed record CharacterAiBackendStatus(
    bool IsAvailable,
    string? Version = null,
    string? Device = null,
    string? Error = null);
