namespace PictureMobver.Application.CharacterStudio;

/// <summary>Provider-neutral connection and capability contract for local character AI backends.</summary>
public interface ICharacterAiBackend
{
    Task<CharacterAiBackendStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<CharacterAiCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default);
}
