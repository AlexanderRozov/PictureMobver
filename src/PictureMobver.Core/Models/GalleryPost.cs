namespace PictureMobver.Core.Models;

/// <summary>Provider-neutral metadata for one remotely hosted gallery post.</summary>
public sealed record GalleryPost(
    string SourceId,
    long Id,
    string PreviewUrl,
    string FileUrl,
    IReadOnlyList<string> Tags,
    int? Width,
    int? Height,
    long? FileSize,
    string? Rating,
    string FileExtension)
{
    /// <summary>Gelbooru sample URL used when the original file URL is unavailable.</summary>
    public string? SampleUrl { get; init; }

    /// <summary>True when <see cref="FileUrl"/> points at a reduced-size sample, not the original file.</summary>
    public bool IsSample { get; init; }

    /// <summary>Original X status URL when this media item came from an X post.</summary>
    public string? SourcePostUrl { get; init; }

    /// <summary>X account handle associated with the source post.</summary>
    public string? SourceAuthor { get; init; }

    /// <summary>Text content of the source X post.</summary>
    public string? SourceText { get; init; }

    /// <summary>Stable media key extracted from the X CDN URL.</summary>
    public string? MediaKey { get; init; }

    public string TagText => string.Join(" ", Tags);
    public string DimensionsText => Width is > 0 && Height is > 0 ? $"{Width} × {Height}" : "Unknown dimensions";
    public string FileSizeText => FileSize is > 0 ? $"{FileSize.Value / 1024d:N0} KB" : "Unknown size";
    public string DisplayTitle => $"{SourceId} #{Id} · {DimensionsText} · {FileSizeText}";
}

/// <summary>Backward-compatible search request with optional provider-neutral structured filters.</summary>
public sealed record GallerySearchRequest(
    string Tags,
    int Page = 1,
    int PageSize = 100,
    IReadOnlyDictionary<string, string>? Filters = null)
{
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

public sealed record GallerySearchPage(
    IReadOnlyList<GalleryPost> Posts,
    int Page,
    bool HasMore,
    long? TotalCount = null,
    bool IsTotalCountExact = true,
    int? TotalPages = null);
