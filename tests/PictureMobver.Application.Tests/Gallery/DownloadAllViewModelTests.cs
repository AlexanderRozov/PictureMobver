using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class DownloadAllViewModelTests
{
    [Fact]
    public async Task Commands_delegate_start_pause_and_stop_to_host()
    {
        var toggles = 0;
        var pauses = 0;
        var stops = 0;
        var viewModel = new DownloadAllViewModel(
            () => { toggles++; return Task.CompletedTask; },
            () => pauses++,
            () => stops++);

        Assert.False(viewModel.PauseCommand.CanExecute(null));
        await viewModel.ToggleCommand.ExecuteAsync();
        Assert.Equal(1, toggles);

        viewModel.IsRunning = true;
        Assert.True(viewModel.PauseCommand.CanExecute(null));
        await viewModel.PauseCommand.ExecuteAsync();
        await viewModel.StopCommand.ExecuteAsync();

        Assert.Equal(1, pauses);
        Assert.Equal(1, stops);
    }

    [Fact]
    public void Progress_updates_are_normalized_and_resettable()
    {
        var viewModel = new DownloadAllViewModel(
            () => Task.CompletedTask, () => { }, () => { });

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
