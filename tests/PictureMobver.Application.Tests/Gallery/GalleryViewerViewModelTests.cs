using Xunit;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryViewerViewModelTests
{
    private static readonly GalleryPost[] Posts =
    [
        CreatePost(1),
        CreatePost(2)
    ];

    [Fact]
    public void Initial_state_exposes_selected_post_and_clamps_index()
    {
        var viewModel = new GalleryViewerViewModel(Posts, 99, (_, _, _) =>
            Task.FromResult(GalleryViewerLoadResult.Loaded));

        Assert.Equal(1, viewModel.PostIndex);
        Assert.Same(Posts[1], viewModel.CurrentPost);
        Assert.Equal(0, viewModel.MediaIndex);
        Assert.False(viewModel.CanGoNext);
        Assert.True(viewModel.CanGoPrevious);
    }

    [Fact]
    public async Task Commands_navigate_within_gallery_then_between_posts()
    {
        var viewModel = new GalleryViewerViewModel(Posts, 0, (_, _, _) =>
            Task.FromResult(GalleryViewerLoadResult.Loaded));
        viewModel.SetMediaCount(2);

        await viewModel.NextCommand.ExecuteAsync();

        Assert.Equal(0, viewModel.PostIndex);
        Assert.Equal(1, viewModel.MediaIndex);
        Assert.Same(Posts[0], viewModel.CurrentPost);

        await viewModel.NextCommand.ExecuteAsync();

        Assert.Equal(1, viewModel.PostIndex);
        Assert.Equal(0, viewModel.MediaIndex);
        Assert.Same(Posts[1], viewModel.CurrentPost);

        viewModel.SetMediaCount(1);
        await viewModel.PreviousCommand.ExecuteAsync();

        Assert.Equal(0, viewModel.PostIndex);
        Assert.Equal(0, viewModel.MediaIndex);
        Assert.Same(Posts[0], viewModel.CurrentPost);
    }

    [Fact]
    public async Task Unknown_count_probes_next_media_and_moves_gallery_only_when_out_of_range()
    {
        var requested = new List<(long PostId, int MediaIndex)>();
        var viewModel = new GalleryViewerViewModel(Posts, 0, (post, mediaIndex, _) =>
        {
            requested.Add((post.Id, mediaIndex));
            return Task.FromResult(post.Id == 1 && mediaIndex == 1
                ? GalleryViewerLoadResult.OutOfRange
                : GalleryViewerLoadResult.Loaded);
        });
        viewModel.SetMediaCount(null);

        await viewModel.NextCommand.ExecuteAsync();

        Assert.Equal(new[] { (1L, 1), (2L, 0) }, requested);
        Assert.Equal(1, viewModel.PostIndex);
        Assert.Equal(0, viewModel.MediaIndex);
        Assert.Same(Posts[1], viewModel.CurrentPost);
    }

    [Fact]
    public async Task Transient_media_failure_rolls_back_without_skipping_gallery()
    {
        var calls = 0;
        var viewModel = new GalleryViewerViewModel(Posts, 0, (_, _, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? GalleryViewerLoadResult.Failed
                : GalleryViewerLoadResult.Loaded);
        });
        viewModel.SetMediaCount(2);

        await viewModel.NextCommand.ExecuteAsync();

        Assert.Equal(2, calls);
        Assert.Equal(0, viewModel.PostIndex);
        Assert.Equal(0, viewModel.MediaIndex);
        Assert.Same(Posts[0], viewModel.CurrentPost);
    }

    [Fact]
    public async Task Loading_state_and_status_cover_async_transitions()
    {
        var completion = new TaskCompletionSource<GalleryViewerLoadResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = new GalleryViewerViewModel(Posts, 0, (_, _, _) => completion.Task);

        var loadTask = viewModel.LoadCurrentAsync();

        Assert.True(viewModel.IsLoading);
        Assert.Contains("Loading", viewModel.Status);

        completion.SetResult(GalleryViewerLoadResult.Loaded);
        Assert.True(await loadTask);
        Assert.False(viewModel.IsLoading);
        Assert.Equal("Loaded", viewModel.Status);
    }

    [Fact]
    public async Task Commands_are_disabled_while_media_is_loading()
    {
        var completion = new TaskCompletionSource<GalleryViewerLoadResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = new GalleryViewerViewModel(Posts, 0, (_, _, _) => completion.Task);
        viewModel.SetMediaCount(2);

        var loadTask = viewModel.LoadCurrentAsync();

        Assert.False(viewModel.NextCommand.CanExecute(null));
        Assert.False(viewModel.PreviousCommand.CanExecute(null));

        completion.SetResult(GalleryViewerLoadResult.Loaded);
        await loadTask;

        Assert.True(viewModel.NextCommand.CanExecute(null));
    }

    private static GalleryPost CreatePost(long id) =>
        new("test", id, $"https://example.test/{id}-preview.jpg",
            $"https://example.test/{id}.jpg", [], null, null, null, null, ".jpg");
}
