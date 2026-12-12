using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GallerySearchProgressTrackerTests
{
    [Fact]
    public void ReportRequestAndPage_AggregateProviderProgress()
    {
        var tracker = new GallerySearchProgressTracker();
        tracker.Begin([("danbooru", "Danbooru")]);

        var request = tracker.ReportRequest(
            new GallerySearchProgress("danbooru", "Danbooru", 1, 4, 0));
        var page = tracker.ReportPage(
            new GallerySearchPageProgress(
                "danbooru", "Danbooru", 1, 1, 4, 1, 4,
                25, 1_000, false, 40, true, null));

        Assert.NotNull(request);
        Assert.NotNull(page);
        Assert.Equal(1, page.PagesReceived);
        Assert.Equal(25, page.ReturnedPosts);
        Assert.Equal<long?>(1_000L, page.TotalCount);
        Assert.False(page.IsTotalCountExact);
        Assert.Equal<int?>(40, page.TotalPages);
        Assert.Equal(1, page.RequestedFirstPage);
        Assert.Equal(4, page.RequestedLastPage);
    }

    [Fact]
    public void RecordPostLoaded_TracksOnlyVisibleAcceptedPosts()
    {
        var tracker = new GallerySearchProgressTracker();
        tracker.Begin([("danbooru", "Danbooru")]);

        tracker.RecordPostLoaded("danbooru");
        tracker.RecordPostLoaded("danbooru");

        Assert.Equal(2, Assert.Single(tracker.GetSnapshots()).LoadedPosts);
    }

    [Fact]
    public void ReportPage_PreservesExactTotalOverLaterEstimate()
    {
        var tracker = new GallerySearchProgressTracker();
        tracker.Begin([("danbooru", "Danbooru")]);

        tracker.ReportPage(new GallerySearchPageProgress(
            "danbooru", "Danbooru", 1, 1, 2, 1, 2,
            10, 100, true, 10, true, null));
        var snapshot = tracker.ReportPage(new GallerySearchPageProgress(
            "danbooru", "Danbooru", 2, 1, 2, 2, 2,
            10, 90, false, 10, true, null));

        Assert.Equal<long?>(100L, snapshot!.TotalCount);
        Assert.True(snapshot.IsTotalCountExact);
    }

    [Fact]
    public void ReportPage_RecordsFailureAndError()
    {
        var tracker = new GallerySearchProgressTracker();
        tracker.Begin([("danbooru", "Danbooru")]);

        var snapshot = tracker.ReportPage(new GallerySearchPageProgress(
            "danbooru", "Danbooru", 3, 3, 3, 1, 1,
            0, null, false, null, false, "network error"));

        Assert.True(snapshot!.IsRequestFailed);
        Assert.Equal("network error", snapshot.LastError);
        Assert.Equal<int?>(3, snapshot.LastErrorPage);
    }
}
