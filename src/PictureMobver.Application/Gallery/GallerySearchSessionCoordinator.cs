namespace PictureMobver.Application.Gallery;

/// <summary>
/// Owns the runtime lifecycle of one gallery search and the shared pause gate used by
/// search-page and thumbnail workers. UI state and rendering remain in the host layer.
/// </summary>
public sealed class GallerySearchSessionCoordinator
{
    private readonly object _sync = new();
    private readonly AsyncPauseGate _pauseGate = new();
    private CancellationTokenSource? _activeRun;

    public bool IsRunning
    {
        get
        {
            lock (_sync)
                return _activeRun is not null;
        }
    }

    public bool IsPaused => _pauseGate.IsPaused;

    public void Pause() => _pauseGate.Pause();

    public void Resume() => _pauseGate.Resume();

    public Task WaitWhilePausedAsync(CancellationToken cancellationToken = default) =>
        _pauseGate.WaitAsync(cancellationToken);

    /// <summary>Runs one search operation with cancellation linked to its owning workflow.</summary>
    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken externalCancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        CancellationTokenSource runCancellation;
        lock (_sync)
        {
            if (_activeRun is not null)
                throw new InvalidOperationException("A gallery search session is already running.");

            runCancellation = CancellationTokenSource.CreateLinkedTokenSource(externalCancellationToken);
            _activeRun = runCancellation;
        }

        try
        {
            return await operation(runCancellation.Token);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activeRun, runCancellation))
                    _activeRun = null;
            }

            runCancellation.Dispose();
        }
    }

    /// <summary>Cancels the current search, if one is active.</summary>
    public void Cancel()
    {
        CancellationTokenSource? activeRun;
        lock (_sync)
            activeRun = _activeRun;

        try
        {
            activeRun?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The operation may have completed after the active token source was read.
        }
    }
}
