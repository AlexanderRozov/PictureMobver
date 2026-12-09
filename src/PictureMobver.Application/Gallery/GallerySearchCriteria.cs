namespace PictureMobver.Application.Gallery;

/// <summary>
/// Immutable, provider-neutral gallery search criteria. Tag normalization and the
/// include/exclude precedence rules live here so no window or code-behind owns them.
/// </summary>
public sealed record GallerySearchCriteria(
    IReadOnlyList<string> IncludedTags,
    IReadOnlyList<string> ExcludedTags,
    string? AdvancedQuery)
{
    public static GallerySearchCriteria Empty { get; } = new([], [], null);

    /// <summary>Builds the legacy provider query string from tags and the advanced query.</summary>
    public string BuildQuery()
    {
        var parts = new List<string>(IncludedTags.Count + ExcludedTags.Count + 4);
        parts.AddRange(IncludedTags);
        parts.AddRange(ExcludedTags.Select(tag => $"-{tag}"));

        if (!string.IsNullOrWhiteSpace(AdvancedQuery))
        {
            parts.AddRange(AdvancedQuery.Split(
                ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return string.Join(' ', parts.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Adds a normalized tag to the include or exclude set. A tag can only exist in one
    /// set: adding it to one side removes it from the other.
    /// </summary>
    public GallerySearchCriteria WithTag(string? rawTag, bool negative = false)
    {
        var tag = NormalizeTag(rawTag);
        if (tag.Length == 0)
            return this;

        var included = IncludedTags
            .Where(value => !string.Equals(value, tag, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var excluded = ExcludedTags
            .Where(value => !string.Equals(value, tag, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var target = negative ? excluded : included;
        var opposite = negative ? included : excluded;
        opposite.RemoveAll(value => string.Equals(value, tag, StringComparison.OrdinalIgnoreCase));
        if (!target.Contains(tag, StringComparer.OrdinalIgnoreCase))
            target.Add(tag);

        return this with { IncludedTags = included, ExcludedTags = excluded };
    }

    /// <summary>Removes a tag from either the include or exclude set.</summary>
    public GallerySearchCriteria WithoutTag(string tag, bool negative = false)
    {
        var target = negative ? ExcludedTags : IncludedTags;
        return this with
        {
            IncludedTags = negative
                ? IncludedTags
                : target.Where(value => !string.Equals(value, tag, StringComparison.OrdinalIgnoreCase)).ToArray(),
            ExcludedTags = negative
                ? target.Where(value => !string.Equals(value, tag, StringComparison.OrdinalIgnoreCase)).ToArray()
                : ExcludedTags
        };
    }

    /// <summary>Replaces the advanced query text, trimming it and treating whitespace as empty.</summary>
    public GallerySearchCriteria WithAdvancedQuery(string? query) =>
        this with { AdvancedQuery = string.IsNullOrWhiteSpace(query) ? null : query.Trim() };

    public static string NormalizeTag(string? rawTag) =>
        string.IsNullOrWhiteSpace(rawTag)
            ? string.Empty
            : rawTag.Trim().Replace(' ', '_');
}
