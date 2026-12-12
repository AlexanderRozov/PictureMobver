namespace PictureMobver.Application.CharacterStudio;

/// <summary>Provider-independent request for a versioned Character Studio workflow.</summary>
public sealed record CharacterGenerationRequest(
    string WorkflowId,
    CharacterGenerationOperation Operation,
    string? Prompt = null,
    string? NegativePrompt = null,
    int? Width = null,
    int? Height = null,
    long? Seed = null,
    IReadOnlyDictionary<string, string>? Parameters = null,
    IReadOnlyList<CharacterGenerationAssetInput>? Assets = null);
