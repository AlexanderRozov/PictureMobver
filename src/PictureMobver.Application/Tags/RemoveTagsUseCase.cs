using PictureMobver.Core.Tags;

namespace PictureMobver.Application.Tags;

public sealed class RemoveTagsUseCase
{
    private readonly ITagRepository _repository;

    public RemoveTagsUseCase(ITagRepository repository) =>
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public async Task ExecuteAsync(
        Guid assetId,
        IReadOnlyCollection<Guid> tagIds,
        TagOrigin? origin = null,
        string? sourceId = null,
        CancellationToken cancellationToken = default)
    {
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset ID is required.", nameof(assetId));
        ArgumentNullException.ThrowIfNull(tagIds);

        foreach (var tagId in tagIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _repository.RemoveAsync(
                assetId, tagId, origin, sourceId, cancellationToken).ConfigureAwait(false);
        }
    }
}
