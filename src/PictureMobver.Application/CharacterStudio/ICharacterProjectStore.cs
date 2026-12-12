using PictureMobver.Core.CharacterStudio;

namespace PictureMobver.Application.CharacterStudio;

/// <summary>Persistence boundary for local, editable Character Studio projects.</summary>
public interface ICharacterProjectStore
{
    Task<CharacterProject> CreateAsync(
        string name,
        string sourceFileName,
        ReadOnlyMemory<byte> sourceImage,
        int canvasWidth,
        int canvasHeight,
        CancellationToken cancellationToken = default);

    Task<CharacterProject?> OpenAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<CharacterProject> SaveAsync(
        CharacterProject project,
        CancellationToken cancellationToken = default);
}
