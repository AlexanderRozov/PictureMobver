using PictureMobver.Core;
using PictureMobver.Core.Tags;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Owns Local Browser tag-metadata hydration and delegates matching to the shared
/// LocalLibrarySearch rules. It does not mutate the library or persist tag changes.
/// </summary>
internal sealed class LocalLibraryFilter
{
    private readonly ITagRepository _tagRepository;

    public LocalLibraryFilter(ITagRepository tagRepository)
    {
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));
    }

    public bool RequiresTagMetadata(string query, bool hasExplicitTagFilters) =>
        LocalLibrarySearch.RequiresTagMetadata(query, hasExplicitTagFilters);

    public bool Matches(
        ImageFileRecord image,
        string query,
        IReadOnlyList<string> includedTags,
        IReadOnlyList<string> excludedTags) =>
        LocalLibrarySearch.Matches(image, query, includedTags, excludedTags);

    public async Task<IReadOnlyList<ImageFileRecord>> HydrateTagMetadataAsync(
        IReadOnlyList<ImageFileRecord> images,
        CancellationToken cancellationToken)
    {
        var unhydrated = images.Where(image => !image.TagMetadataLoaded).ToArray();
        if (unhydrated.Length == 0)
            return images;

        var tagAssignments = await _tagRepository.GetAssignmentsByLocationPathsAsync(
            unhydrated.Select(image => image.FullPath).ToArray(),
            cancellationToken);

        var hydratedByPath = new Dictionary<string, ImageFileRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var image in unhydrated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!tagAssignments.TryGetValue(image.FullPath, out var assignments))
            {
                hydratedByPath[image.FullPath] = image with
                {
                    LocalTags = [],
                    ProviderTags = [],
                    TagMetadataLoaded = true
                };
                continue;
            }

            var localTags = assignments
                .Where(assignment => assignment.Origin == TagOrigin.Local)
                .Select(assignment => assignment.OriginalTag)
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var providerTags = assignments
                .Where(assignment => assignment.Origin == TagOrigin.Provider)
                .Select(assignment =>
                {
                    var tag = assignment.OriginalTag;
                    return string.IsNullOrWhiteSpace(assignment.SourceId)
                        ? tag
                        : string.IsNullOrWhiteSpace(tag) ? null : $"{assignment.SourceId}: {tag}";
                })
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            hydratedByPath[image.FullPath] = image with
            {
                LocalTags = localTags,
                ProviderTags = providerTags,
                TagMetadataLoaded = true
            };
        }

        return images.Select(image =>
            hydratedByPath.TryGetValue(image.FullPath, out var updated) ? updated : image).ToArray();
    }
}
