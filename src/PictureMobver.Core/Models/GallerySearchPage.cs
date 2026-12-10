namespace PictureMobver.Core.Models;

public sealed record GallerySearchPage(
    IReadOnlyList<GalleryPost> Posts,
    int Page,
    bool HasMore,
    long? TotalCount = null,
    bool IsTotalCountExact = true,
    int? TotalPages = null,
    string? NextCursor = null);
