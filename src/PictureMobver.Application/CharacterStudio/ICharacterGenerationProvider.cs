namespace PictureMobver.Application.CharacterStudio;

/// <summary>Provider-neutral generation lifecycle. Implementations translate requests into backend-specific workflows.</summary>
public interface ICharacterGenerationProvider : ICharacterAiBackend
{
    Task<CharacterGenerationJob> SubmitAsync(
        CharacterGenerationRequest request,
        CancellationToken cancellationToken = default);

    Task<CharacterGenerationJob> GetJobAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    Task<Stream> OpenOutputAsync(
        string jobId,
        string outputId,
        CancellationToken cancellationToken = default);

    Task CancelAsync(
        string jobId,
        CancellationToken cancellationToken = default);
}
