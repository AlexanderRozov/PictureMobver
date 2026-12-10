using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryThumbnailSchedulerTests
{
    [Fact]
    public void CreateNextBatch_PrioritizesVisibleItemsThenContinuesBackgroundCursor()
    {
        var scheduler = new GalleryThumbnailScheduler();
        var items = Enumerable.Repeat(new GalleryThumbnailItemState(false, false), 100).ToArray();

        var first = scheduler.CreateNextBatch(items, [40, 41, 42], batchSize: 8, maximumVisiblePriority: 3);
        Assert.Equal(new[] { 40, 41, 42, 0, 1, 2, 3, 4 }, first);
        Assert.Equal(0, scheduler.NextIndex);

        var second = scheduler.CreateNextBatch(items, [40, 41, 42], batchSize: 8, maximumVisiblePriority: 3);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, second);
    }

    [Fact]
    public void AdvanceCursorPastSettled_PreservesUnsettledItemsAndRestoresCursor()
    {
        var scheduler = new GalleryThumbnailScheduler();
        var items = new[]
        {
            new GalleryThumbnailItemState(true, false),
            new GalleryThumbnailItemState(false, true),
            new GalleryThumbnailItemState(false, false),
            new GalleryThumbnailItemState(false, false)
        };

        Assert.False(scheduler.AdvanceCursorPastSettled(items));
        Assert.Equal(2, scheduler.NextIndex);

        scheduler.RestoreCursor(1, items.Length);
        Assert.False(scheduler.AdvanceCursorPastSettled(items));
        Assert.Equal(2, scheduler.NextIndex);
    }

    [Theory]
    [InlineData(false, 10_001, 0, 0, true)]
    [InlineData(false, 0, 9_900, 200, true)]
    [InlineData(true, 50_000, 10_000, 1_000, false)]
    [InlineData(false, 10_000, 0, 0, false)]
    public void ShouldSuppressForLargeResult_RespectsThresholdAndExplicitOverride(
        bool allowLarge,
        long estimated,
        int discovered,
        int incoming,
        bool expected)
    {
        var scheduler = new GalleryThumbnailScheduler();

        Assert.Equal(
            expected,
            scheduler.ShouldSuppressForLargeResult(allowLarge, estimated, discovered, incoming));
    }

    [Fact]
    public void GetVisibleIndexes_UsesViewportRowsAndOverscan()
    {
        var scheduler = new GalleryThumbnailScheduler();

        var indexes = scheduler.GetVisibleIndexes(
            itemCount: 200,
            viewportWidth: 728,
            viewportHeight: 452,
            verticalOffset: 904);

        Assert.Equal(24, indexes.Length);
        Assert.Equal(8, indexes[0]);
    }
}
