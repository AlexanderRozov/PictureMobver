namespace PictureMobver.Infrastructure.CharacterStudio;

public enum ComfyUiFailureKind
{
    Unavailable,
    Timeout,
    RateLimited,
    Rejected,
    InvalidWorkflow,
    MissingNodes,
    ModelMissing,
    NotFound,
    InvalidResponse,
    InvalidOutput,
    OutputTooLarge
}
