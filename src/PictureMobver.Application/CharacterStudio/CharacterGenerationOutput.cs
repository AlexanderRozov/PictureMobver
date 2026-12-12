namespace PictureMobver.Application.CharacterStudio;

/// <summary>Provider-neutral reference to a completed generation artifact.</summary>
public sealed record CharacterGenerationOutput(string Id, string MediaType, long? Length = null);
