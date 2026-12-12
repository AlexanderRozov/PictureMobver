using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GallerySearchSessionCoordinatorTests
{
    [Fact]
    public async Task ExecuteAsync_TracksRunningStateUntilOperationCompletes()
    {
        var session = new GallerySearchSessionCoordinator();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = session.ExecuteAsync(async _ =>
        {
            entered.SetResult();
            await release.Task;
            return 42;
        });

        await entered.Task;
        Assert.True(session.IsRunning);

        release.SetResult();
        Assert.Equal(42, await run);
        Assert.False(session.IsRunning);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsConcurrentSearches()
    {
        var session = new GallerySearchSessionCoordinator();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = session.ExecuteAsync(async _ =>
        {
            entered.SetResult();
            await release.Task;
            return true;
        });

        await entered.Task;
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.ExecuteAsync(_ => Task.FromResult(false)));

        release.SetResult();
        Assert.True(await first);
    }

    [Fact]
    public async Task Cancel_CancelsActiveOperationAndResetsRunningState()
    {
        var session = new GallerySearchSessionCoordinator();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = session.ExecuteAsync(async cancellationToken =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return true;
        });

        await entered.Task;
        session.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.False(session.IsRunning);
    }

    [Fact]
    public async Task ExecuteAsync_ObservesExternalCancellation()
    {
        var session = new GallerySearchSessionCoordinator();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = session.ExecuteAsync(async cancellationToken =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return true;
        }, cancellation.Token);

        await entered.Task;
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.False(session.IsRunning);
    }

    [Fact]
    public async Task PauseAndResume_ControlTheSharedWorkerGate()
    {
        var session = new GallerySearchSessionCoordinator();
        session.Pause();

        var wait = session.WaitWhilePausedAsync();
        Assert.True(session.IsPaused);
        Assert.False(wait.IsCompleted);

        session.Resume();
        await wait;
        Assert.False(session.IsPaused);
    }
}
