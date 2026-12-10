namespace PictureMobver.Application.Gallery;

/// <summary>
/// Coordinates browser session restore/capture and the conversion between persisted search
/// state and the immutable Application search criteria.
/// </summary>
public sealed class GalleryBrowserSessionCoordinator
{
    private readonly IGalleryBrowserSessionStore _store;

    public GalleryBrowserSessionCoordinator(IGalleryBrowserSessionStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public GalleryBrowserSessionState Restore() =>
        _store.Load() ?? new GalleryBrowserSessionState();

    public bool HasRestorableSearch(GalleryBrowserSessionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return !string.IsNullOrWhiteSpace(state.AdvancedQuery) ||
               state.IncludedTags.Count > 0 ||
               state.ExcludedTags.Count > 0;
    }

    public GallerySearchCriteria CreateSearchCriteria(GalleryBrowserSessionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new GallerySearchCriteria(
            state.IncludedTags.ToArray(),
            state.ExcludedTags.ToArray(),
            state.AdvancedQuery);
    }

    public GalleryBrowserSessionState Capture(
        IEnumerable<string> selectedSources,
        GallerySearchCriteria criteria,
        string? advancedQuery,
        int page,
        int thumbnailNextIndex,
        double scrollOffset,
        bool allowLargeResultThumbnails,
        bool backgroundThumbnailLoading,
        int thumbnailConcurrency,
        bool isPaused,
        int loadedThumbnailCount,
        int thumbnailErrorCount)
    {
        ArgumentNullException.ThrowIfNull(selectedSources);
        ArgumentNullException.ThrowIfNull(criteria);

        return new GalleryBrowserSessionState
        {
            SelectedSources = selectedSources
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            IncludedTags = criteria.IncludedTags.ToList(),
            ExcludedTags = criteria.ExcludedTags.ToList(),
            AdvancedQuery = advancedQuery ?? string.Empty,
            Page = Math.Max(1, page),
            ThumbnailNextIndex = Math.Max(0, thumbnailNextIndex),
            ScrollOffset = Math.Max(0, scrollOffset),
            AllowLargeResultThumbnails = allowLargeResultThumbnails,
            BackgroundThumbnailLoading = backgroundThumbnailLoading,
            ThumbnailConcurrency = Math.Clamp(thumbnailConcurrency, 1, 8),
            IsPaused = isPaused,
            LoadedThumbnailCount = Math.Max(0, loadedThumbnailCount),
            ThumbnailErrorCount = Math.Max(0, thumbnailErrorCount)
        };
    }

    public void Save(GalleryBrowserSessionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _store.Save(state);
    }
}
