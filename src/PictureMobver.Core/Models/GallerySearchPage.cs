namespace PictureMobver.Core.Models;

public sealed record GallerySearchPage(
    IReadOnlyList<GalleryPost> Posts,
    int Page,
    bool HasMore,
    long? TotalCount = null,
    bool IsTotalCountExact = true,
    int? TotalPages = null)
{
    /// <summary>Opaque cursor for the next provider page, when the source uses cursor pagination.</summary>
    public string? NextCursor { get; init; }
}
