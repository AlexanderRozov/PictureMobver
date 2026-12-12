using PictureMobver.App.Features.Gallery;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using Xunit;

namespace PictureMobver.App.Tests.Gallery;

public sealed class GalleryViewerControllerTests
{
    private static readonly GalleryPost[] Posts =
    [
        CreatePost(1),
        CreatePost(2)
    ];

    [Fact]
    public void Initial_state_exposes_selected_post_and_clamps_index()
    {
        var (controller, state) = CreateController(99, (_, _, _) =>
            Task.FromResult(GalleryViewerLoadResult.Loaded));

        Assert.Equal(1, controller.PostIndex);
        Assert.Same(Posts[1], state.CurrentPost);
        Assert.Equal(0, state.MediaIndex);
        Assert.False(state.CanGoNext);
        Assert.True(state.CanGoPrevious);
    }

    [Fact]
    public async Task Initial_load_uses_selected_post_instead_of_empty_view_state()
    {
        GalleryPost? requestedPost = null;
        var (controller, state) = CreateController(1, (post, _, _) =>
        {
            requestedPost = post;
            return Task.FromResult(GalleryViewerLoadResult.Loaded);
        });

        Assert.Same(Posts[1], controller.CurrentPost);
        Assert.Same(Posts[1], state.CurrentPost);
        Assert.True(await controller.LoadCurrentAsync());
        Assert.Same(Posts[1], requestedPost);
    }

    [Fact]
    public async Task Successful_load_schedules_prefetch_for_navigator_next_position()
    {
        var state = new GalleryViewerState();
        var prefetched = new List<ViewerPosition?>();
        var controller = new GalleryViewerController(
            Posts, 0, state,
            (_, _, _) => Task.FromResult(GalleryViewerLoadResult.Loaded),
            position => prefetched.Add(position));
        controller.SetMediaCount(2);

        await controller.LoadCurrentAsync();

        var next = Assert.Single(prefetched);
        Assert.True(next.HasValue);
        Assert.Equal(0, next.Value.PostIndex);
        Assert.Equal(1, next.Value.MediaIndex);
    }

    [Fact]
    public async Task Navigation_moves_through_media_then_between_posts()
    {
        var (controller, state) = CreateController(0, (_, _, _) =>
            Task.FromResult(GalleryViewerLoadResult.Loaded));
        controller.SetMediaCount(2);

        await controller.NavigateNextAsync();
        Assert.Equal(0, controller.PostIndex);
        Assert.Equal(1, state.MediaIndex);

        await controller.NavigateNextAsync();
        Assert.Equal(1, controller.PostIndex);
        Assert.Equal(0, state.MediaIndex);
        Assert.Same(Posts[1], state.CurrentPost);

        controller.SetMediaCount(1);
        await controller.NavigatePreviousAsync();
        Assert.Equal(0, controller.PostIndex);
        Assert.Equal(0, state.MediaIndex);
    }

    [Fact]
    public async Task Unknown_count_probes_next_media_before_moving_to_next_post()
    {
        var requested = new List<(long PostId, int MediaIndex)>();
        var (controller, state) = CreateController(0, (post, mediaIndex, _) =>
        {
            requested.Add((post.Id, mediaIndex));
            return Task.FromResult(post.Id == 1 && mediaIndex == 1
                ? GalleryViewerLoadResult.OutOfRange
                : GalleryViewerLoadResult.Loaded);
        });
        controller.SetMediaCount(null);

        await controller.NavigateNextAsync();

        Assert.Equal(new[] { (1L, 1), (2L, 0) }, requested);
        Assert.Equal(1, controller.PostIndex);
        Assert.Equal(0, state.MediaIndex);
        Assert.Same(Posts[1], state.CurrentPost);
    }

    [Fact]
    public async Task Transient_media_failure_rolls_back_without_skipping_post()
    {
        var calls = 0;
        var (controller, state) = CreateController(0, (_, _, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? GalleryViewerLoadResult.Failed
                : GalleryViewerLoadResult.Loaded);
        });
        controller.SetMediaCount(2);

        await controller.NavigateNextAsync();

        Assert.Equal(2, calls);
        Assert.Equal(0, controller.PostIndex);
        Assert.Equal(0, state.MediaIndex);
        Assert.Same(Posts[0], state.CurrentPost);
    }

    [Fact]
    public async Task Loading_state_and_status_cover_async_transitions()
    {
        var completion = new TaskCompletionSource<GalleryViewerLoadResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var (controller, state) = CreateController(0, (_, _, _) => completion.Task);

        var loadTask = controller.LoadCurrentAsync();

        Assert.True(state.IsLoading);
        Assert.Contains("Loading", state.Status);

        completion.SetResult(GalleryViewerLoadResult.Loaded);
        Assert.True(await loadTask);
        Assert.False(state.IsLoading);
        Assert.Equal("Loaded", state.Status);
    }

    [Fact]
    public async Task Cancellation_from_loader_is_not_reported_as_a_media_failure()
    {
        var (controller, state) = CreateController(0, (_, _, _) =>
            Task.FromException<GalleryViewerLoadResult>(new OperationCanceledException()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.LoadCurrentAsync());

        Assert.False(state.IsLoading);
        Assert.Equal("Loading cancelled.", state.Status);
    }

    private static (GalleryViewerController Controller, GalleryViewerState State) CreateController(
        int selectedIndex,
        Func<GalleryPost, int, CancellationToken, Task<GalleryViewerLoadResult>> load)
    {
        var state = new GalleryViewerState();
        return (new GalleryViewerController(Posts, selectedIndex, state, load), state);
    }

    private static GalleryPost CreatePost(long id) =>
        new("test", id, $"https://example.test/{id}-preview.jpg",
            $"https://example.test/{id}.jpg", [], null, null, null, null, ".jpg");
}
