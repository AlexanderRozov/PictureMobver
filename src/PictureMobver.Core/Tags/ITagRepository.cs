namespace PictureMobver.Core.Tags;

public interface ITagRepository
{
    Task<Tag?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Tag>> SearchAsync(
        string query,
        int limit = 50,
        CancellationToken cancellationToken = default);

    Task<Tag> GetOrCreateAsync(
        string tagNamespace,
        string name,
        CancellationToken cancellationToken = default);

    Task AssignAsync(
        IReadOnlyCollection<MediaTagAssignment> assignments,
        CancellationToken cancellationToken = default);

    Task RemoveAsync(
        Guid assetId,
        Guid tagId,
        TagOrigin? origin = null,
        string? sourceId = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaTagAssignment>> GetAssetTagsAsync(
        Guid assetId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads imported and local tag assignments for already-indexed media locations.
    /// This does not register files or hash their contents.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<MediaTagAssignment>>> GetAssignmentsByLocationPathsAsync(
        IReadOnlyCollection<string> fullPaths,
        CancellationToken cancellationToken = default);

    Task AddAliasAsync(
        Guid aliasTagId,
        Guid canonicalTagId,
        CancellationToken cancellationToken = default);

    Task AddParentAsync(
        Guid childTagId,
        Guid parentTagId,
        CancellationToken cancellationToken = default);

    Task MergeAsync(
        Guid sourceTagId,
        Guid targetTagId,
        CancellationToken cancellationToken = default);
}
