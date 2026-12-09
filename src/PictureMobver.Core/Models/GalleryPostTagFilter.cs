namespace PictureMobver.Core.Models;

/// <summary>Applies source-independent include/exclude rules to gallery post metadata.</summary>
public static class GalleryPostTagFilter
{
    /// <summary>
    /// Returns true only when every included tag is present and no excluded tag is present.
    /// E-Hentai currently exposes gallery titles instead of structured tags, so title words
    /// are used as a fallback for both include and exclude matching.
    /// </summary>
    public static bool Matches(
        GalleryPost post,
        IReadOnlyCollection<string> includedTags,
        IReadOnlyCollection<string> excludedTags) =>
        Matches(post, [], includedTags, excludedTags);

    /// <summary>
    /// Matches the provider metadata plus optional local tags assigned by the user.
    /// Each included tag must be present in either collection; one excluded tag is enough
    /// to hide the post.
    /// </summary>
    public static bool Matches(
        GalleryPost post,
        IReadOnlyCollection<string> additionalTags,
        IReadOnlyCollection<string> includedTags,
        IReadOnlyCollection<string> excludedTags)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(additionalTags);
        ArgumentNullException.ThrowIfNull(includedTags);
        ArgumentNullException.ThrowIfNull(excludedTags);

        foreach (var includedTag in includedTags)
        {
            if (string.IsNullOrWhiteSpace(includedTag))
                continue;
            if (!ContainsTag(post, includedTag) && !ContainsTag(additionalTags, includedTag))
                return false;
        }

        foreach (var excludedTag in excludedTags)
        {
            if (!string.IsNullOrWhiteSpace(excludedTag) &&
                (ContainsTag(post, excludedTag) || ContainsTag(additionalTags, excludedTag)))
                return false;
        }

        return true;
    }

    /// <summary>Returns true when a post contains any excluded tag.</summary>
    public static bool IsExcludedByTags(GalleryPost post, IReadOnlyCollection<string> excludedTags)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(excludedTags);

        return excludedTags.Any(tag => !string.IsNullOrWhiteSpace(tag) && ContainsTag(post, tag));
    }

    public static bool ContainsTag(GalleryPost post, string tag)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        var normalized = NormalizeTag(tag);
        if (post.Tags.Any(value => string.Equals(NormalizeTag(value), normalized,
                StringComparison.OrdinalIgnoreCase)))
            return true;

        return post.SourceId.Equals("e-hentai", StringComparison.OrdinalIgnoreCase) &&
               TitleContainsTerm(post.Tags, tag);
    }

    private static bool ContainsTag(IReadOnlyCollection<string> tags, string tag)
    {
        var normalized = NormalizeTag(tag);
        return tags.Any(value => string.Equals(NormalizeTag(value), normalized,
            StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeTag(string value) => value.Trim().Replace(' ', '_');

    private static bool TitleContainsTerm(IReadOnlyList<string> titleParts, string term)
    {
        var title = string.Join(' ', titleParts).Replace('_', ' ');
        var normalizedTitle = $" {NormalizeTitle(title)} ";
        var normalizedTerm = $" {NormalizeTitle(term.Replace('_', ' ').Trim())} ";
        return normalizedTerm.Length > 2 &&
               normalizedTitle.Contains(normalizedTerm, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeTitle(string value)
    {
        var characters = value.Select(character =>
            char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : ' ').ToArray();
        return string.Join(' ', new string(characters)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
