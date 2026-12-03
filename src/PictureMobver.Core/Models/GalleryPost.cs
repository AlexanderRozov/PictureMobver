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

    /// <summary>Original X/Twitter status URL when this media belongs to a social post.</summary>
    public string? SourcePostUrl { get; init; }

    /// <summary>Author handle supplied by the source page.</summary>
    public string? SourceAuthor { get; init; }

    /// <summary>Post text supplied by the source page.</summary>
    public string? SourceText { get; init; }

    /// <summary>Stable source-specific media identifier, when available.</summary>
    public string? MediaKey { get; init; }

    public string TagText => string.Join(" ", Tags);
    public string DimensionsText => Width is > 0 && Height is > 0 ? $"{Width} × {Height}" : "Unknown dimensions";
    public string FileSizeText => FileSize is > 0 ? $"{FileSize.Value / 1024d:N0} KB" : "Unknown size";
    public string DisplayTitle => $"{SourceId} #{Id} · {DimensionsText} · {FileSizeText}";
}

public sealed record GallerySearchRequest(string Tags, int Page = 1, int PageSize = 100);

public sealed record GallerySearchPage(
    IReadOnlyList<GalleryPost> Posts,
    int Page,
    bool HasMore,
    long? TotalCount = null,
    bool IsTotalCountExact = true,
    int? TotalPages = null);
