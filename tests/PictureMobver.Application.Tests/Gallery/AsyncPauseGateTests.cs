using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class AsyncPauseGateTests
{
    [Fact]
    public async Task WaitAsync_RemainsBlockedUntilResumed()
    {
        var gate = new AsyncPauseGate();
        gate.Pause();

        var wait = gate.WaitAsync();

        Assert.False(wait.IsCompleted);
        gate.Resume();
        await wait;
    }

    [Fact]
    public async Task WaitAsync_ObservesCancellationWhilePaused()
    {
        var gate = new AsyncPauseGate();
        gate.Pause();
        using var cancellation = new CancellationTokenSource();

        var wait = gate.WaitAsync(cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Fact]
    public async Task ResumeBeforeWait_DoesNotBlockNextOperation()
    {
        var gate = new AsyncPauseGate();

        gate.Pause();
        gate.Resume();

        await gate.WaitAsync();
    }
}
