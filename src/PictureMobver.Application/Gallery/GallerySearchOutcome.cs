using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>Complete result of an aggregation run across the selected providers.</summary>
public sealed record GallerySearchOutcome(
    IReadOnlyList<GallerySourceSearchResult> Sources,
    int Page,
    string Query)
{
    public IReadOnlyList<GalleryPost> Posts { get; } =
        Sources.SelectMany(source => source.Posts).ToArray();

    public bool HasMore => Sources.Any(source => source.HasMore);

    public IReadOnlyList<string> IncompleteReasons { get; } =
        Sources.SelectMany(source => source.IncompleteReasons).ToArray();

    public IReadOnlyList<GallerySourceSearchResult> KnownTotals { get; } =
        Sources.Where(source => source.TotalCount.HasValue).ToArray();

    public bool AllCountsExact =>
        Sources.Count > 0 && Sources.All(source => source.TotalCount.HasValue && source.IsTotalCountExact);

    public long? CombinedExactTotal => AllCountsExact
        ? Sources.Sum(source => source.TotalCount!.Value)
        : null;
}
