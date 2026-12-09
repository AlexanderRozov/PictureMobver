using PictureMobver.Core.Tags;

namespace PictureMobver.Application.Tags;

/// <summary>Resolves a tag input to its persisted canonical tag record.</summary>
public sealed class GetOrCreateTagUseCase
{
    private readonly ITagRepository _repository;

    public GetOrCreateTagUseCase(ITagRepository repository) =>
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public Task<Tag> ExecuteAsync(
        TagInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new ArgumentException("Tag name is required.", nameof(input));

        return _repository.GetOrCreateAsync(
            input.Namespace ?? string.Empty,
            input.Name,
            cancellationToken);
    }
}
