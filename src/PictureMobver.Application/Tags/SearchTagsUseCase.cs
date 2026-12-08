using PictureMobver.Core.Tags;

namespace PictureMobver.Application.Tags;

public sealed class SearchTagsUseCase
{
    private readonly ITagRepository _repository;

    public SearchTagsUseCase(ITagRepository repository) =>
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public Task<IReadOnlyList<Tag>> ExecuteAsync(
        string query,
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        _repository.SearchAsync(query, limit, cancellationToken);
}
