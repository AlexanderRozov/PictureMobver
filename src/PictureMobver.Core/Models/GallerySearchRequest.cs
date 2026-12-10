namespace PictureMobver.Core.Models;

public sealed record GallerySearchRequest(
    string Tags,
    int Page = 1,
    int PageSize = 100,
    IReadOnlyDictionary<string, string>? Filters = null)
{
    /// <summary>Opaque provider pagination cursor; null for numeric-page providers.</summary>
    public string? Cursor { get; init; }
    /// <summary>Combines legacy tag syntax with structured key/value filters for existing provider parsers.</summary>
    public string ToQueryText()
    {
        if (Filters is null || Filters.Count == 0)
            return Tags ?? string.Empty;

        var structuredTokens = new List<string>(Filters.Count);
        foreach (var filter in Filters.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var key = filter.Key?.Trim().ToLowerInvariant();
            var value = filter.Value?.Trim();
            if (string.IsNullOrWhiteSpace(key) ||
                key.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
                throw new ArgumentException("Structured filter keys may contain only ASCII letters, digits and underscores.", nameof(Filters));
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace))
                throw new ArgumentException($"Structured filter '{key}' must have a non-empty single-token value.", nameof(Filters));

            structuredTokens.Add($"{key}:{value}");
        }

        var legacy = Tags?.Trim() ?? string.Empty;
        return legacy.Length == 0
            ? string.Join(' ', structuredTokens)
            : legacy + " " + string.Join(' ', structuredTokens);
    }
}
