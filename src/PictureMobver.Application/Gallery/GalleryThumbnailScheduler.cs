namespace PictureMobver.Application.Gallery;

public readonly record struct GalleryThumbnailItemState(bool IsLoaded, bool IsFailed)
{
    public bool IsSettled => IsLoaded || IsFailed;
}

/// <summary>
/// Owns thumbnail viewport selection, visible-item promotion and the resumable background cursor.
/// It operates on indexes and immutable item states, not Avalonia controls or bitmap objects.
/// </summary>
public sealed class GalleryThumbnailScheduler
{
    private const double DefaultItemWidth = 182d;
    private const double DefaultItemHeight = 226d;
    private const int OverscanRows = 2;
    public const int LargeResultThreshold = 10_000;
    private readonly HashSet<int> _viewportPrioritySeen = [];

    public int NextIndex { get; private set; }

    public bool ShouldSuppressForLargeResult(
        bool allowLargeResultThumbnails,
        long estimatedTotal,
        int discoveredCount,
        int incomingCount) =>
        !allowLargeResultThumbnails &&
        (estimatedTotal > LargeResultThreshold ||
         (long)discoveredCount + incomingCount > LargeResultThreshold);

    public void Reset()
    {
        NextIndex = 0;
        _viewportPrioritySeen.Clear();
    }

    public void RestoreCursor(int nextIndex, int itemCount)
    {
        NextIndex = Math.Clamp(nextIndex, 0, Math.Max(0, itemCount));
    }

    public void SetCursor(int nextIndex) => NextIndex = Math.Max(0, nextIndex);

    public int[] GetVisibleIndexes(
        int itemCount,
        double viewportWidth,
        double viewportHeight,
        double verticalOffset,
        double itemWidth = DefaultItemWidth,
        double itemHeight = DefaultItemHeight)
    {
        if (itemCount <= 0 || viewportWidth <= 0 || viewportHeight <= 0 ||
            itemWidth <= 0 || itemHeight <= 0)
            return [];

        var columns = Math.Max(1, (int)(viewportWidth / itemWidth));
        var firstVisibleRow = Math.Max(0, (int)(verticalOffset / itemHeight));
        var visibleRows = Math.Max(1, (int)Math.Ceiling(viewportHeight / itemHeight));
        var firstIndex = Math.Max(0, (firstVisibleRow - OverscanRows) * columns);
        var itemCountInWindow = Math.Min(itemCount - firstIndex, (visibleRows + OverscanRows * 2) * columns);
        if (itemCountInWindow <= 0)
            return [];

        return Enumerable.Range(firstIndex, itemCountInWindow).ToArray();
    }

    public int[] CreateNextBatch(
        IReadOnlyList<GalleryThumbnailItemState> items,
        IReadOnlyList<int> visibleIndexes,
        int batchSize,
        int maximumVisiblePriority)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(visibleIndexes);
        if (batchSize < 1)
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        if (maximumVisiblePriority < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumVisiblePriority));

        if (items.Count == 0)
        {
            NextIndex = 0;
            return [];
        }

        RestoreCursor(NextIndex, items.Count);
        var priorityLimit = Math.Min(batchSize, maximumVisiblePriority);
        var visiblePriority = visibleIndexes
            .Where(index => (uint)index < (uint)items.Count &&
                            !items[index].IsSettled &&
                            _viewportPrioritySeen.Add(index))
            .Take(priorityLimit)
            .ToArray();

        var prioritized = visiblePriority.ToHashSet();
        var background = new List<int>(batchSize - visiblePriority.Length);
        for (var index = NextIndex;
             index < items.Count && background.Count < batchSize - visiblePriority.Length;
             index++)
        {
            if (!prioritized.Contains(index) && !items[index].IsSettled)
                background.Add(index);
        }

        var batch = visiblePriority.Concat(background).Distinct().ToArray();
        if (batch.Length > 0)
            return batch;

        AdvanceCursorPastSettled(items);
        return NextIndex < items.Count ? [NextIndex] : [];
    }

    public bool AdvanceCursorPastSettled(IReadOnlyList<GalleryThumbnailItemState> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        RestoreCursor(NextIndex, items.Count);
        while (NextIndex < items.Count && items[NextIndex].IsSettled)
            NextIndex++;
        return NextIndex >= items.Count;
    }
}
