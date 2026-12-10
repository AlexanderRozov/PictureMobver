using PictureMobver.Application.Tags;
using PictureMobver.Core.Media;
using PictureMobver.Core.Models;
using PictureMobver.Core.Tags;

namespace PictureMobver.Application.Gallery;

public sealed record GalleryLocalTagItem(Guid TagId, string FullName);

public sealed record GalleryLocalTagSnapshot(
    Guid AssetId,
    IReadOnlyList<GalleryLocalTagItem> Tags);

/// <summary>
/// Coordinates the local tag workflow for gallery posts. Asset registration, provider-tag
/// import, local assignment/removal and lookup are application use cases over Core ports.
/// </summary>
public sealed class GalleryLocalTagService
{
    private readonly IMediaLibraryRepository _mediaLibrary;
    private readonly IMediaAssetRegistrar _assetRegistrar;
    private readonly ITagRepository _tags;
    private readonly GetOrCreateTagUseCase _getOrCreate;
    private readonly AssignTagsUseCase _assign;
    private readonly RemoveTagsUseCase _remove;
    private readonly SearchTagsUseCase _search;

    public GalleryLocalTagService(
        IMediaLibraryRepository mediaLibrary,
        IMediaAssetRegistrar assetRegistrar,
        ITagRepository tags)
    {
        _mediaLibrary = mediaLibrary ?? throw new ArgumentNullException(nameof(mediaLibrary));
        _assetRegistrar = assetRegistrar ?? throw new ArgumentNullException(nameof(assetRegistrar));
        _tags = tags ?? throw new ArgumentNullException(nameof(tags));
        _getOrCreate = new GetOrCreateTagUseCase(_tags);
        _assign = new AssignTagsUseCase(_tags);
        _remove = new RemoveTagsUseCase(_tags);
        _search = new SearchTagsUseCase(_tags);
    }

    public async Task<GalleryLocalTagSnapshot> LoadLocalTagsAsync(
        string localPath,
        GalleryPost post,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentNullException.ThrowIfNull(post);
        cancellationToken.ThrowIfCancellationRequested();

        var assetId = await EnsureAssetRegisteredAsync(localPath, cancellationToken);
        await ImportProviderTagsAsync(assetId, post, cancellationToken);
        var assignments = await _tags.GetAssetTagsAsync(assetId, cancellationToken);
        var localAssignments = assignments
            .Where(assignment => assignment.Origin == TagOrigin.Local)
            .ToArray();

        var result = new List<GalleryLocalTagItem>(localAssignments.Length);
        foreach (var assignment in localAssignments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullName = assignment.OriginalTag;
            if (string.IsNullOrWhiteSpace(fullName))
            {
                var tag = await _tags.GetByIdAsync(assignment.TagId, cancellationToken);
                fullName = tag?.FullName ?? assignment.TagId.ToString("N");
            }

            result.Add(new GalleryLocalTagItem(assignment.TagId, fullName));
        }

        return new GalleryLocalTagSnapshot(assetId, result);
    }

    /// <summary>
    /// Persists provider tags as soon as a downloaded file is available, without requiring
    /// the user to open the tag editor first.
    /// </summary>
    public async Task ImportProviderTagsForDownloadedFileAsync(
        string localPath,
        GalleryPost post,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentNullException.ThrowIfNull(post);
        cancellationToken.ThrowIfCancellationRequested();

        var assetId = await EnsureAssetRegisteredAsync(localPath, cancellationToken);
        await ImportProviderTagsAsync(assetId, post, cancellationToken);
    }

    private async Task<Guid> EnsureAssetRegisteredAsync(
        string localPath,
        CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(localPath);
        if (!fileInfo.Exists)
            throw new FileNotFoundException("The downloaded media file is unavailable.", localPath);

        var location = await _mediaLibrary.FindLocationByPathAsync(localPath, cancellationToken);
        var locationIsCurrent = location is { IsAvailable: true } &&
            location.FileSize == fileInfo.Length &&
            location.LastWriteTimeUtc.ToUniversalTime().Ticks == fileInfo.LastWriteTimeUtc.Ticks;
        if (locationIsCurrent)
            return location!.AssetId;

        var asset = await _assetRegistrar.RegisterFileAsync(localPath, cancellationToken);
        return asset.Id;
    }

    public async Task<IReadOnlyList<string>> LoadKnownLocalTagsAsync(
        string localPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        var location = await _mediaLibrary.FindLocationByPathAsync(localPath, cancellationToken);
        if (location is null)
            return [];

        var assignments = await _tags.GetAssetTagsAsync(location.AssetId, cancellationToken);
        return assignments
            .Where(assignment => assignment.Origin == TagOrigin.Local)
            .Select(assignment => assignment.OriginalTag)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Cast<string>()
            .ToArray();
    }

    public async Task<IReadOnlyList<string>> SearchSuggestionsAsync(
        string prefix,
        int limit = 30,
        CancellationToken cancellationToken = default)
    {
        var tags = await _search.ExecuteAsync(prefix, limit, cancellationToken);
        return tags.Select(tag => tag.FullName).ToArray();
    }

    public async Task AddLocalTagAsync(
        Guid assetId,
        string? rawTag,
        CancellationToken cancellationToken = default)
    {
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset ID is required.", nameof(assetId));

        var (tagNamespace, name) = SplitTag(rawTag);
        if (name.Length == 0)
            return;

        await _assign.ExecuteAsync(
            assetId,
            [new TagInput(tagNamespace, name)],
            TagOrigin.Local,
            cancellationToken: cancellationToken);
    }

    public Task RemoveLocalTagAsync(
        Guid assetId,
        Guid tagId,
        CancellationToken cancellationToken = default) =>
        _remove.ExecuteAsync(assetId, [tagId], TagOrigin.Local, cancellationToken: cancellationToken);

    private async Task ImportProviderTagsAsync(
        Guid assetId,
        GalleryPost post,
        CancellationToken cancellationToken)
    {
        if (post.Tags.Count == 0)
            return;

        var assignments = new List<MediaTagAssignment>(post.Tags.Count);
        foreach (var rawTag in post.Tags.Where(value => !string.IsNullOrWhiteSpace(value))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (tagNamespace, name) = SplitTag(rawTag);
            if (name.Length == 0)
                continue;

            var tag = await _getOrCreate.ExecuteAsync(
                new TagInput(tagNamespace, name), cancellationToken);
            assignments.Add(new MediaTagAssignment(
                assetId,
                tag.Id,
                TagOrigin.Provider,
                post.SourceId,
                rawTag.Trim(),
                null,
                DateTimeOffset.UtcNow));
        }

        if (assignments.Count > 0)
            await _tags.AssignAsync(assignments, cancellationToken);
    }

    private static (string Namespace, string Name) SplitTag(string? rawTag)
    {
        if (string.IsNullOrWhiteSpace(rawTag))
            return (string.Empty, string.Empty);

        var value = rawTag.Trim();
        var separator = value.IndexOf(':');
        if (separator > 0 && separator < value.Length - 1)
        {
            return (
                value[..separator].Trim(),
                value[(separator + 1)..].Trim().Replace(' ', '_'));
        }

        return (string.Empty, value.Replace(' ', '_'));
    }
}
