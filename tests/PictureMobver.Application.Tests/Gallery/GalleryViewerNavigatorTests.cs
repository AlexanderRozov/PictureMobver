using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryViewerNavigatorTests
{
    [Fact]
    public void Single_image_gallery_has_no_navigation()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 1,
            PostIndex = 0,
            MediaIndex = 0,
            MediaCount = 1,
            MediaCountKnown = true
        };

        Assert.Equal(ViewerStep.None, navigator.PlanNext());
        Assert.Equal(ViewerStep.None, navigator.PlanPrevious());
        Assert.False(navigator.CanGoNext);
        Assert.False(navigator.CanGoPrevious);
        Assert.Null(navigator.PeekNext());
    }

    [Fact]
    public void Empty_gallery_has_no_navigation_or_prefetch_position()
    {
        var navigator = new GalleryViewerNavigator { PostCount = 0 };
        navigator.MediaIndex = 1;
        navigator.SetMediaCount(null);

        Assert.Equal(ViewerStep.None, navigator.PlanNext());
        Assert.Equal(ViewerStep.None, navigator.PlanPrevious());
        Assert.False(navigator.CanGoNext);
        Assert.False(navigator.CanGoPrevious);
        Assert.Null(navigator.PeekNext());
        Assert.False(navigator.TryMoveToGallery(1));
        Assert.False(navigator.TryMoveToGallery(0));
        Assert.False(navigator.TryMoveToGallery(-1));
    }

    [Fact]
    public void Next_moves_through_media_before_moving_to_next_gallery()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 2,
            PostIndex = 0,
            MediaCount = 3,
            MediaCountKnown = true
        };

        Assert.Equal(ViewerStep.NextMedia, navigator.PlanNext());

        navigator.MediaIndex = 1;
        Assert.Equal(ViewerStep.NextMedia, navigator.PlanNext());

        navigator.MediaIndex = 2;
        Assert.Equal(ViewerStep.NextGallery, navigator.PlanNext());
        Assert.Equal(new ViewerPosition(1, 0), navigator.PeekNext());

        Assert.True(navigator.TryMoveToGallery(1));
        Assert.Equal(1, navigator.PostIndex);
        Assert.Equal(0, navigator.MediaIndex);
        Assert.Equal(ViewerStep.PreviousGallery, navigator.PlanPrevious());
    }

    [Fact]
    public void Previous_moves_through_media_before_moving_to_previous_gallery()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 2,
            PostIndex = 1,
            MediaCount = 2,
            MediaIndex = 1,
            MediaCountKnown = true
        };

        Assert.Equal(ViewerStep.PreviousMedia, navigator.PlanPrevious());

        navigator.MediaIndex = 0;
        Assert.Equal(ViewerStep.PreviousGallery, navigator.PlanPrevious());

        Assert.True(navigator.TryMoveToGallery(-1));
        Assert.Equal(0, navigator.PostIndex);
        Assert.Equal(0, navigator.MediaIndex);
        Assert.Equal(ViewerStep.None, navigator.PlanPrevious());
    }

    [Fact]
    public void Previous_from_first_media_of_first_gallery_is_a_no_op()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 3,
            PostIndex = 0,
            MediaIndex = 0,
            MediaCount = 4,
            MediaCountKnown = true
        };

        Assert.Equal(ViewerStep.None, navigator.PlanPrevious());
        Assert.False(navigator.CanGoPrevious);
        Assert.False(navigator.TryMoveToGallery(-1));
        Assert.Equal(new ViewerPosition(0, 0), new ViewerPosition(navigator.PostIndex, navigator.MediaIndex));
    }

    [Fact]
    public void Unknown_media_count_probes_next_index_before_ending_gallery()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 1,
            PostIndex = 0
        };
        navigator.SetMediaCount(null);

        Assert.False(navigator.MediaCountKnown);
        Assert.Equal(ViewerStep.NextMedia, navigator.PlanNext());
        Assert.Equal(new ViewerPosition(0, 1), navigator.PeekNext());

        navigator.MarkMediaEnded(0);

        Assert.True(navigator.MediaCountKnown);
        Assert.Equal(1, navigator.MediaCount);
        Assert.Equal(ViewerStep.None, navigator.PlanNext());
        Assert.False(navigator.CanGoNext);
        Assert.Null(navigator.PeekNext());
    }

    [Fact]
    public void Unknown_media_count_preserves_current_media_index()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 1,
            PostIndex = 0,
            MediaIndex = 3,
            MediaCount = 4,
            MediaCountKnown = true
        };

        navigator.SetMediaCount(null);

        Assert.Equal(3, navigator.MediaIndex);
        Assert.Equal(1, navigator.MediaCount);
        Assert.False(navigator.MediaCountKnown);
        Assert.Equal(ViewerStep.NextMedia, navigator.PlanNext());
        Assert.Equal(new ViewerPosition(0, 4), navigator.PeekNext());
    }

    [Fact]
    public void Unknown_media_count_moves_to_next_gallery_only_after_probe_reports_end()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 2,
            PostIndex = 0
        };
        navigator.SetMediaCount(null);

        Assert.Equal(ViewerStep.NextMedia, navigator.PlanNext());

        navigator.MarkMediaEnded(0);

        Assert.Equal(ViewerStep.NextGallery, navigator.PlanNext());
        Assert.Equal(new ViewerPosition(1, 0), navigator.PeekNext());
    }

    [Fact]
    public void Unknown_media_count_allows_next_probe_even_at_last_gallery()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 1,
            PostIndex = 0,
            MediaIndex = 2
        };
        navigator.SetMediaCount(null);

        Assert.True(navigator.CanGoNext);
        Assert.Equal(ViewerStep.NextMedia, navigator.PlanNext());
        Assert.Equal(new ViewerPosition(0, 3), navigator.PeekNext());

        navigator.MarkMediaEnded(2);

        Assert.False(navigator.CanGoNext);
        Assert.Equal(ViewerStep.None, navigator.PlanNext());
        Assert.Null(navigator.PeekNext());
    }

    [Fact]
    public void Set_media_count_clamps_current_media_index()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 1,
            PostIndex = 0,
            MediaIndex = 5
        };

        navigator.SetMediaCount(2);

        Assert.Equal(2, navigator.MediaCount);
        Assert.True(navigator.MediaCountKnown);
        Assert.Equal(1, navigator.MediaIndex);
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 1, 0)]
    [InlineData(2, 3, 2)]
    [InlineData(5, 2, 1)]
    [InlineData(-1, 2, 0)]
    public void Set_media_count_normalizes_count_and_current_index(int reportedCount, int expectedCount, int expectedIndex)
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 1,
            PostIndex = 0,
            MediaIndex = 2
        };

        navigator.SetMediaCount(reportedCount);

        Assert.Equal(expectedCount, navigator.MediaCount);
        Assert.Equal(expectedIndex, navigator.MediaIndex);
        Assert.True(navigator.MediaCountKnown);
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 2, 1)]
    [InlineData(3, 4, 3)]
    public void Mark_media_ended_sets_count_to_last_valid_index_plus_one(int lastValidIndex, int expectedCount, int expectedIndex)
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 1,
            PostIndex = 0,
            MediaIndex = 7,
            MediaCountKnown = false
        };

        navigator.MarkMediaEnded(lastValidIndex);

        Assert.Equal(expectedCount, navigator.MediaCount);
        Assert.Equal(expectedIndex, navigator.MediaIndex);
        Assert.True(navigator.MediaCountKnown);
        Assert.Equal(ViewerStep.None, navigator.PlanNext());
    }

    [Fact]
    public void Moving_outside_gallery_boundaries_does_not_change_position()
    {
        var navigator = new GalleryViewerNavigator
        {
            PostCount = 2,
            PostIndex = 0,
            MediaIndex = 1
        };

        Assert.False(navigator.TryMoveToGallery(-1));
        Assert.Equal(new ViewerPosition(0, 1), new ViewerPosition(navigator.PostIndex, navigator.MediaIndex));

        navigator.PostIndex = 1;
        Assert.False(navigator.TryMoveToGallery(1));
        Assert.Equal(new ViewerPosition(1, 1), new ViewerPosition(navigator.PostIndex, navigator.MediaIndex));
    }
}
