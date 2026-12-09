using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>Per-source aggregation outcome, including pagination and completeness metadata.</summary>
public sealed record GallerySourceSearchResult(
    string SourceId,
    string DisplayName,
    IReadOnlyList<GalleryPost> Posts,
    long? TotalCount,
    bool IsTotalCountExact,
    int? TotalPages,
    bool HasMore,
    IReadOnlyList<string> IncompleteReasons)
{
    public int PostCount => Posts.Count;
}
