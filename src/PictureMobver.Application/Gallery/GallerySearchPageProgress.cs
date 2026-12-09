namespace PictureMobver.Application.Gallery;

/// <summary>Result metadata emitted immediately after one provider page request completes.</summary>
public sealed record GallerySearchPageProgress(
    string SourceId,
    string DisplayName,
    int Page,
    int RequestedFirstPage,
    int RequestedLastPage,
    int PagesCompletedInBatch,
    int PagesInBatch,
    int ReturnedPostCount,
    long? TotalCount,
    bool IsTotalCountExact,
    int? TotalPages,
    bool HasMore,
    string? Error);
