using PictureMobver.App.ViewModels;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using Xunit;

namespace PictureMobver.App.Tests.ViewModels;

public sealed class GalleryQueueViewModelTests
{
    [Fact]
    public async Task Enqueue_and_clear_all_commands_keep_queue_state_consistent()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.db"));
            var viewModel = new GalleryQueueViewModel(queue);

            var loaded = await viewModel.LoadAsync();
            Assert.True(loaded.IsSuccess);

            var added = await viewModel.EnqueueAsync(
                [CreatePost(101), CreatePost(102)], directory);

            Assert.Equal(2, added);
            Assert.Equal(2, viewModel.TotalCount);
            Assert.Equal(2, viewModel.PendingCount);
            Assert.True(viewModel.ClearAllCommand.CanExecute(null));

            await viewModel.ClearAllCommand.ExecuteAsync();

            Assert.Empty(viewModel.Items);
            Assert.Equal(0, viewModel.TotalCount);
            Assert.Equal(0, viewModel.PendingCount);
            Assert.False(viewModel.ClearAllCommand.CanExecute(null));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Selected_items_command_removes_only_selected_queue_entries()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.db"));
            var viewModel = new GalleryQueueViewModel(queue);
            Assert.True((await viewModel.LoadAsync()).IsSuccess);
            await viewModel.EnqueueAsync(
                [CreatePost(201), CreatePost(202), CreatePost(203)], directory);

            viewModel.SelectedItems = viewModel.Items
                .Where(item => item.PostId == 202)
                .ToArray();

            Assert.True(viewModel.RemoveSelectedCommand.CanExecute(null));
            await viewModel.RemoveSelectedCommand.ExecuteAsync();

            Assert.Equal(2, viewModel.TotalCount);
            Assert.DoesNotContain(viewModel.Items, item => item.PostId == 202);
            Assert.Contains(viewModel.Items, item => item.PostId == 201);
            Assert.Contains(viewModel.Items, item => item.PostId == 203);
            Assert.False(viewModel.RemoveSelectedCommand.CanExecute(null));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Destination_and_refresh_update_retry_command_availability()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.db"));
            var viewModel = new GalleryQueueViewModel(queue);
            Assert.True((await viewModel.LoadAsync()).IsSuccess);

            viewModel.DestinationDirectory = directory;
            await viewModel.EnqueueAsync([CreatePost(301)], directory);
            viewModel.Refresh();

            Assert.Equal(directory, viewModel.DestinationDirectory);
            Assert.Equal(1, viewModel.PendingCount);
            Assert.False(viewModel.RetryFailedCommand.CanExecute(null));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static GalleryPost CreatePost(long id) => new(
        "fake", id,
        "https://example.test/preview.jpg",
        "https://example.test/original.jpg",
        Array.Empty<string>(),
        100, 100, 1024, "s", ".jpg");

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PictureMobver.App.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
