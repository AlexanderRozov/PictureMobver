namespace PictureMobver.Application.CharacterStudio;

/// <summary>Provider-neutral set of capabilities exposed by an AI backend.</summary>
public sealed record CharacterAiCapabilities(IReadOnlySet<string> AvailableOperations, IReadOnlySet<string> AvailableNodeTypes)
{
    public bool SupportsNode(string nodeType) =>
        !string.IsNullOrWhiteSpace(nodeType) && AvailableNodeTypes.Contains(nodeType);
}
