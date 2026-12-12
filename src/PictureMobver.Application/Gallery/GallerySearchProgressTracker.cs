namespace PictureMobver.Application.Gallery;

/// <summary>Immutable, UI-neutral snapshot of live progress for one gallery source.</summary>
public sealed record GallerySearchProgressSnapshot(
    string SourceId,
    string DisplayName,
    int PagesReceived,
    int ReturnedPosts,
    int LoadedPosts,
    int? TotalPages,
    long? TotalCount,
    bool IsTotalCountExact,
    int RequestedFirstPage,
    int RequestedLastPage,
    int CompletedPagesInBatch,
    int PagesInBatch,
    int CompletedPage,
    bool IsRequestFailed,
    string? LastError,
    int? LastErrorPage);

/// <summary>
/// Aggregates concurrent provider callbacks into stable per-source progress snapshots.
/// It contains no UI types, localized strings, or presentation decisions.
/// </summary>
public sealed class GallerySearchProgressTracker
{
    private readonly object _sync = new();
    private readonly Dictionary<string, MutableProgress> _sources =
        new(StringComparer.OrdinalIgnoreCase);

    public void Begin(IEnumerable<(string SourceId, string DisplayName)> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        lock (_sync)
        {
            _sources.Clear();
            foreach (var (sourceId, displayName) in sources)
            {
                if (string.IsNullOrWhiteSpace(sourceId))
                    continue;

                _sources[sourceId] = new MutableProgress(sourceId, displayName ?? string.Empty);
            }
        }
    }

    public GallerySearchProgressSnapshot? ReportRequest(GallerySearchProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);

        lock (_sync)
        {
            if (!_sources.TryGetValue(progress.SourceId, out var state))
                return null;

            state.RequestedFirstPage = progress.FirstPage;
            state.RequestedLastPage = progress.LastPage;
            state.IsRequestFailed = false;
            return state.CreateSnapshot();
        }
    }

    public GallerySearchProgressSnapshot? ReportPage(GallerySearchPageProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);

        lock (_sync)
        {
            if (!_sources.TryGetValue(progress.SourceId, out var state))
                return null;

            state.PagesReceived++;
            state.ReturnedPosts += progress.ReturnedPostCount;
            if (progress.TotalCount.HasValue &&
                (!state.TotalCount.HasValue || progress.IsTotalCountExact || !state.IsTotalCountExact))
            {
                state.TotalCount = progress.TotalCount;
                state.IsTotalCountExact = progress.IsTotalCountExact;
            }

            state.TotalPages ??= progress.TotalPages;
            state.CompletedPagesInBatch = progress.PagesCompletedInBatch;
            state.PagesInBatch = progress.PagesInBatch;
            state.CompletedPage = progress.Page;
            state.IsRequestFailed = progress.Error is not null;

            if (progress.Error is not null)
            {
                state.LastError = progress.Error;
                state.LastErrorPage = progress.Page;
            }
            else if (!progress.HasMore && progress.TotalPages is null)
                state.TotalPages ??= progress.Page;

            return state.CreateSnapshot();
        }
    }

    public GallerySearchProgressSnapshot? RecordPostLoaded(string sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        lock (_sync)
        {
            if (!_sources.TryGetValue(sourceId, out var state))
                return null;

            state.LoadedPosts++;
            return state.CreateSnapshot();
        }
    }

    public IReadOnlyList<GallerySearchProgressSnapshot> GetSnapshots()
    {
        lock (_sync)
            return _sources.Values.Select(state => state.CreateSnapshot()).ToArray();
    }

    private sealed class MutableProgress(string sourceId, string displayName)
    {
        public string SourceId { get; } = sourceId;
        public string DisplayName { get; } = displayName;
        public int PagesReceived { get; set; }
        public int ReturnedPosts { get; set; }
        public int LoadedPosts { get; set; }
        public int? TotalPages { get; set; }
        public long? TotalCount { get; set; }
        public bool IsTotalCountExact { get; set; }
        public int RequestedFirstPage { get; set; }
        public int RequestedLastPage { get; set; }
        public int CompletedPagesInBatch { get; set; }
        public int PagesInBatch { get; set; }
        public int CompletedPage { get; set; }
        public bool IsRequestFailed { get; set; }
        public string? LastError { get; set; }
        public int? LastErrorPage { get; set; }

        public GallerySearchProgressSnapshot CreateSnapshot() => new(
            SourceId,
            DisplayName,
            PagesReceived,
            ReturnedPosts,
            LoadedPosts,
            TotalPages,
            TotalCount,
            IsTotalCountExact,
            RequestedFirstPage,
            RequestedLastPage,
            CompletedPagesInBatch,
            PagesInBatch,
            CompletedPage,
            IsRequestFailed,
            LastError,
            LastErrorPage);
    }
}
