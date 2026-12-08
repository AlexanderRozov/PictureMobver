using PictureMobver.Core.Tags;

namespace PictureMobver.Application.Tags;

public sealed class MergeTagsUseCase
{
    private readonly ITagRepository _repository;

    public MergeTagsUseCase(ITagRepository repository) =>
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public Task ExecuteAsync(
        Guid sourceTagId,
        Guid targetTagId,
        CancellationToken cancellationToken = default) =>
        _repository.MergeAsync(sourceTagId, targetTagId, cancellationToken);
}
