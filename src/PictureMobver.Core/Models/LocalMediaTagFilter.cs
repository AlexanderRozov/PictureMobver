namespace PictureMobver.Core.Models;

/// <summary>
/// Applies exact include/exclude rules to tags assigned to a local media asset.
/// Provider tags are stored in the UI as "source-id: original-tag"; the source prefix
/// is ignored for matching so the same tag can be selected regardless of its source.
/// </summary>
public static class LocalMediaTagFilter
{
    public static bool Matches(
        IReadOnlyCollection<string> localTags,
        IReadOnlyCollection<string> providerTags,
        IReadOnlyCollection<string> includedTags,
        IReadOnlyCollection<string> excludedTags)
    {
        ArgumentNullException.ThrowIfNull(localTags);
        ArgumentNullException.ThrowIfNull(providerTags);
        ArgumentNullException.ThrowIfNull(includedTags);
        ArgumentNullException.ThrowIfNull(excludedTags);

        foreach (var tag in includedTags)
        {
            if (!string.IsNullOrWhiteSpace(tag) && !Contains(localTags, providerTags, tag))
                return false;
        }

        foreach (var tag in excludedTags)
        {
            if (!string.IsNullOrWhiteSpace(tag) && Contains(localTags, providerTags, tag))
                return false;
        }

        return true;
    }

    private static bool Contains(
        IReadOnlyCollection<string> localTags,
        IReadOnlyCollection<string> providerTags,
        string expected)
    {
        var normalizedExpected = Normalize(expected);
        if (localTags.Any(tag => Normalize(tag) == normalizedExpected))
            return true;

        return providerTags.Any(tag =>
        {
            var rawTag = GetOriginalProviderTag(tag);
            return Normalize(rawTag) == normalizedExpected;
        });
    }

    private static string GetOriginalProviderTag(string displayTag)
    {
        // LocalLibraryController displays imported tags as "<source id>: <original tag>".
        var separator = displayTag.IndexOf(": ", StringComparison.Ordinal);
        return separator > 0 ? displayTag[(separator + 2)..] : displayTag;
    }

    private static string Normalize(string value) =>
        value.Trim().Replace(' ', '_').ToLowerInvariant();
}
