namespace PictureMobver.Application.Gallery;

/// <summary>
/// An asynchronous pause gate for long-running gallery discovery and thumbnail
/// workers. Pausing does not cancel the operation or discard its current cursor.
/// In-flight HTTP requests may finish; no subsequent work starts until resumed.
/// </summary>
public sealed class AsyncPauseGate
{
    private readonly object _sync = new();
    private TaskCompletionSource _resumeSignal = CompletedSignal();
    private bool _isPaused;

    public bool IsPaused
    {
        get { lock (_sync) return _isPaused; }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_isPaused) return;
            _isPaused = true;
            _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (!_isPaused) return;
            _isPaused = false;
            _resumeSignal.TrySetResult();
        }
    }

    public async Task WaitAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task resumeTask;
            lock (_sync)
            {
                if (!_isPaused) return;
                resumeTask = _resumeSignal.Task;
            }

            await resumeTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static TaskCompletionSource CompletedSignal()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.SetResult();
        return signal;
    }
}