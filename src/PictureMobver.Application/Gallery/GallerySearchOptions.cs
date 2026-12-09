namespace PictureMobver.Application.Gallery;

/// <summary>Immutable options for a multi-provider gallery aggregation run.</summary>
public sealed record GallerySearchOptions(
    int Page = 1,
    int PageSize = 50,
    int SafetyPageLimit = 2_500,
    int PageConcurrency = 4)
{
    public int NormalizedPage => Math.Max(1, Page);
    public int NormalizedPageSize => Math.Clamp(PageSize, 1, 200);
    public int NormalizedSafetyPageLimit => Math.Max(1, SafetyPageLimit);
    public int NormalizedPageConcurrency => Math.Clamp(PageConcurrency, 1, 16);

    /// <summary>When set, an unfinished Download all session caps discovery depth.</summary>
    public int? PageLimit { get; init; }

    /// <summary>When set, discovery stops after this many posts were accepted by the pipeline.</summary>
    public int? ImageLimit { get; init; }

    /// <summary>The Download all workflow intentionally advances one page per provider.</summary>
    public bool NavigateOnly { get; init; }
}
