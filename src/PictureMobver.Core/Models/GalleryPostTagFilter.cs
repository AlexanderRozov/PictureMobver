namespace PictureMobver.Core.Models;

/// <summary>Applies source-independent exclusion rules to gallery post metadata.</summary>
public static class GalleryPostTagFilter
{
    /// <summary>
    /// Returns true when a post contains any excluded tag. E-Hentai currently exposes
    /// gallery titles instead of structured tags, so title words are used as a fallback.
    /// </summary>
    public static bool IsExcludedByTags(GalleryPost post, IReadOnlyCollection<string> excludedTags)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(excludedTags);

        if (excludedTags.Count == 0)
            return false;

        foreach (var excludedTag in excludedTags)
        {
            if (string.IsNullOrWhiteSpace(excludedTag))
                continue;

            var normalized = NormalizeTag(excludedTag);
            if (post.Tags.Any(tag => string.Equals(NormalizeTag(tag), normalized,
                    StringComparison.OrdinalIgnoreCase)))
                return true;

            if (post.SourceId.Equals("e-hentai", StringComparison.OrdinalIgnoreCase) &&
                TitleContainsTerm(post.Tags, excludedTag))
                return true;
        }

        return false;
    }

    private static string NormalizeTag(string value) => value.Trim().Replace(' ', '_');

    private static bool TitleContainsTerm(IReadOnlyList<string> titleParts, string excludedTag)
    {
        var title = string.Join(' ', titleParts).Replace('_', ' ');
        var term = excludedTag.Replace('_', ' ').Trim();
        if (term.Length == 0)
            return false;

        var normalizedTitle = $" {NormalizeTitle(title)} ";
        var normalizedTerm = $" {NormalizeTitle(term)} ";
        return normalizedTitle.Contains(normalizedTerm, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeTitle(string value)
    {
        var characters = value.Select(character =>
            char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : ' ').ToArray();
        return string.Join(' ', new string(characters)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
