using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryBrowserSessionCoordinatorTests
{
    [Fact]
    public void Capture_NormalizesAndOrdersPersistedBrowserState()
    {
        var store = new InMemorySessionStore();
        var coordinator = new GalleryBrowserSessionCoordinator(store);
        var criteria = GallerySearchCriteria.Empty
            .WithTag("blue hair")
            .WithTag("watermark", negative: true)
            .WithAdvancedQuery("rating:s");

        var state = coordinator.Capture(
            ["gelbooru", "danbooru"],
            criteria,
            "rating:s",
            page: 0,
            thumbnailNextIndex: -10,
            scrollOffset: -2,
            allowLargeResultThumbnails: true,
            backgroundThumbnailLoading: false,
            thumbnailConcurrency: 99,
            isPaused: true,
            loadedThumbnailCount: -1,
            thumbnailErrorCount: 3);

        Assert.Equal(new[] { "danbooru", "gelbooru" }, state.SelectedSources);
        Assert.Equal(new[] { "blue_hair" }, state.IncludedTags);
        Assert.Equal(new[] { "watermark" }, state.ExcludedTags);
        Assert.Equal(1, state.Page);
        Assert.Equal(0, state.ThumbnailNextIndex);
        Assert.Equal(0, state.ScrollOffset);
        Assert.Equal(8, state.ThumbnailConcurrency);
        Assert.Equal(0, state.LoadedThumbnailCount);
        Assert.Equal(3, state.ThumbnailErrorCount);
    }

    [Fact]
    public void Restore_ProvidesCriteriaAndDetectsEmptySearch()
    {
        var store = new InMemorySessionStore
        {
            State = new GalleryBrowserSessionState
            {
                IncludedTags = ["blue_hair"],
                ExcludedTags = ["watermark"],
                AdvancedQuery = "rating:s"
            }
        };
        var coordinator = new GalleryBrowserSessionCoordinator(store);

        var restored = coordinator.Restore();
        var criteria = coordinator.CreateSearchCriteria(restored);

        Assert.True(coordinator.HasRestorableSearch(restored));
        Assert.Equal("blue_hair -watermark rating:s", criteria.BuildQuery());
        Assert.False(coordinator.HasRestorableSearch(new GalleryBrowserSessionState()));
    }

    private sealed class InMemorySessionStore : IGalleryBrowserSessionStore
    {
        public GalleryBrowserSessionState State { get; set; } = new();
        public GalleryBrowserSessionState Load() => State;
        public void Save(GalleryBrowserSessionState state) => State = state;
    }
}
