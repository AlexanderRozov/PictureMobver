using PictureMobver.Core.Tags;

namespace PictureMobver.Application.Tags;

/// <summary>Creates missing tags and assigns them to a media asset as one batch.</summary>
public sealed class AssignTagsUseCase
{
    private readonly ITagRepository _repository;

    public AssignTagsUseCase(ITagRepository repository) =>
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public async Task ExecuteAsync(
        Guid assetId,
        IReadOnlyCollection<TagInput> tags,
        TagOrigin origin = TagOrigin.Local,
        string? sourceId = null,
        CancellationToken cancellationToken = default)
    {
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset ID is required.", nameof(assetId));
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.Count == 0)
            return;

        var assignments = new List<MediaTagAssignment>(tags.Count);
        var seen = new HashSet<Guid>();
        var now = DateTimeOffset.UtcNow;

        foreach (var input in tags)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (input is null)
                continue;

            var tag = await _repository.GetOrCreateAsync(
                input.Namespace, input.Name, cancellationToken).ConfigureAwait(false);
            if (!seen.Add(tag.Id))
                continue;

            assignments.Add(new MediaTagAssignment(
                assetId, tag.Id, origin, sourceId, tag.FullName, null, now));
        }

        await _repository.AssignAsync(assignments, cancellationToken).ConfigureAwait(false);
    }
}
