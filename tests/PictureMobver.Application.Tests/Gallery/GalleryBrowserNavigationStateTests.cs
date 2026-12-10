using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryBrowserNavigationStateTests
{
    [Fact]
    public void SourceSelection_ResetsPageAndMorePagesStateOnlyWhenChanged()
    {
        var state = new GalleryBrowserNavigationState();
        state.ApplySearchOutcome(page: 7, hasMore: true);

        Assert.False(state.SetSourceSelected("danbooru", selected: true));
        Assert.Equal(7, state.CurrentPage);
        Assert.True(state.HasMore);

        Assert.True(state.SetSourceSelected("gelbooru", selected: true));
        Assert.Equal(1, state.CurrentPage);
        Assert.False(state.HasMore);
        Assert.Contains("gelbooru", state.SelectedSourceIds);
    }

    [Fact]
    public void RestoreSources_ReplacesSelectionAndResetsNavigation()
    {
        var state = new GalleryBrowserNavigationState();
        state.SetSourceSelected("gelbooru", selected: true);
        state.ApplySearchOutcome(page: 12, hasMore: true);

        state.RestoreSelectedSources(["pixiv", "danbooru", "pixiv", " "]);

        Assert.Equal(new[] { "danbooru", "pixiv" }, state.SelectedSourceIds);
        Assert.Equal(1, state.CurrentPage);
        Assert.False(state.HasMore);
    }

    [Fact]
    public void SearchAndPageTransitions_PreserveRequestedPageUnlessReset()
    {
        var state = new GalleryBrowserNavigationState();

        Assert.Equal(1, state.BeginSearch(resetPage: false));
        state.ApplySearchOutcome(page: 4, hasMore: true);
        Assert.True(state.TryAdvancePage());
        Assert.Equal(5, state.CurrentPage);
        Assert.False(state.HasMore);
        Assert.False(state.TryAdvancePage());

        state.ApplySearchOutcome(page: 5, hasMore: true);
        Assert.Equal(1, state.BeginSearch(resetPage: true));
        Assert.False(state.HasMore);
    }

    [Fact]
    public void SetPage_ClampsInvalidValues()
    {
        var state = new GalleryBrowserNavigationState();

        state.SetPage(0);
        Assert.Equal(1, state.CurrentPage);

        state.SetPage(-20);
        Assert.Equal(1, state.CurrentPage);
    }
}
