namespace PictureMobver.Infrastructure.CharacterStudio;

/// <summary>Accepted ComfyUI prompt/job identity.</summary>
public sealed record ComfyUiPromptResult(string PromptId, int? QueueNumber);
