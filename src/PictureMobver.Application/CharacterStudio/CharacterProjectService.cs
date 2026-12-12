using PictureMobver.Core.CharacterStudio;

namespace PictureMobver.Application.CharacterStudio;

/// <summary>Application entry point for creating, opening and saving local character projects.</summary>
public sealed class CharacterProjectService(ICharacterProjectStore store)
{
    private readonly ICharacterProjectStore _store = store ?? throw new ArgumentNullException(nameof(store));

    public Task<CharacterProject> CreateAsync(
        string name,
        string sourceFileName,
        ReadOnlyMemory<byte> sourceImage,
        int canvasWidth,
        int canvasHeight,
        CancellationToken cancellationToken = default) =>
        _store.CreateAsync(name, sourceFileName, sourceImage, canvasWidth, canvasHeight, cancellationToken);

    public Task<CharacterProject?> OpenAsync(
        Guid projectId,
        CancellationToken cancellationToken = default) =>
        _store.OpenAsync(projectId, cancellationToken);

    public Task<CharacterProject> SaveAsync(
        CharacterProject project,
        CancellationToken cancellationToken = default) =>
        _store.SaveAsync(project, cancellationToken);
}
