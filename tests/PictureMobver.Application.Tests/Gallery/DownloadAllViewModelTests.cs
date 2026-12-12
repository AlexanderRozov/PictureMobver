using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class DownloadAllViewModelTests
{
    [Fact]
    public void State_changes_raise_property_notifications()
    {
        var viewModel = new DownloadAllViewModel();
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        viewModel.IsRunning = true;
        viewModel.SetStatus("Discovering posts");

        Assert.Contains(nameof(viewModel.IsRunning), changed);
        Assert.Equal("Discovering posts", viewModel.Status);
    }

    [Fact]
    public void Progress_updates_are_normalized_and_resettable()
    {
        var viewModel = new DownloadAllViewModel();

        viewModel.UpdateDiscovery(page: 4, totalPages: 10, discovered: 250, queued: 200);
        viewModel.UpdatePageProgress(page: 4, totalPages: 50, discovered: 250, completed: 32, skipped: 5, reduced: 2, failed: 1);

        Assert.Equal(4, viewModel.CurrentPage);
        Assert.Equal(50, viewModel.TotalPages);
        Assert.Equal(250, viewModel.DiscoveredCount);
        Assert.Equal(210, viewModel.QueuedCount);
        Assert.Equal(32, viewModel.CompletedCount);
        Assert.Equal(5, viewModel.SkippedCount);
        Assert.Equal(2, viewModel.ReducedCount);
        Assert.Equal(1, viewModel.FailedCount);

        viewModel.ResetProgress();

        Assert.Equal(0, viewModel.CurrentPage);
        Assert.Equal(0, viewModel.TotalPages);
        Assert.Equal(0, viewModel.DiscoveredCount);
        Assert.Equal(0, viewModel.QueuedCount);
        Assert.Equal(0, viewModel.CompletedCount);
        Assert.Equal(0, viewModel.FailedCount);
    }
}
