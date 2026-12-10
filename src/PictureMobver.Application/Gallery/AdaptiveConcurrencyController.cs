namespace PictureMobver.Application.Gallery;

/// <summary>
/// Per-source adaptive request gate. It reduces concurrency and applies cooldown after
/// throttling, then gradually restores concurrency after sustained success.
/// </summary>
public sealed class AdaptiveConcurrencyController(int initialLimit, int maximumLimit)
{
    private readonly object _sync = new();
    private TaskCompletionSource _changed = NewSignal();
    private int _limit = initialLimit;
    private int _active;
    private int _successes;
    private int _consecutiveFailures;
    private DateTimeOffset _cooldownUntil = DateTimeOffset.MinValue;

    public int CurrentLimit { get { lock (_sync) return _limit; } }
    public int MaximumLimit => maximumLimit;
    public int ActiveCount { get { lock (_sync) return _active; } }

    public async ValueTask<IAsyncDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task waitTask;
            TimeSpan delay;
            lock (_sync)
            {
                var now = DateTimeOffset.UtcNow;
                delay = _cooldownUntil > now ? _cooldownUntil - now : TimeSpan.Zero;
                if (delay == TimeSpan.Zero && _active < _limit)
                {
                    _active++;
                    return new AdaptiveConcurrencyLease(this);
                }
                waitTask = _changed.Task;
            }

            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken);
            else
                await waitTask.WaitAsync(cancellationToken);
        }
    }

    public void ReportSuccess()
    {
        lock (_sync)
        {
            _consecutiveFailures = 0;
            if (++_successes >= 10 && _limit < maximumLimit)
            {
                _limit++;
                _successes = 0;
            }
            Pulse();
        }
    }

    public void ReportFailure(bool rateLimited)
    {
        lock (_sync)
        {
            _successes = 0;
            _consecutiveFailures = Math.Min(_consecutiveFailures + 1, 6);
            _limit = Math.Max(1, _limit / 2);
            var seconds = rateLimited
                ? Math.Min(5 * (1 << (_consecutiveFailures - 1)), 60)
                : Math.Min(2 * (1 << (_consecutiveFailures - 1)), 30);
            _cooldownUntil = DateTimeOffset.UtcNow.AddSeconds(seconds);
            Pulse();
        }
    }

    internal void Release()
    {
        lock (_sync)
        {
            _active = Math.Max(0, _active - 1);
            Pulse();
        }
    }

    private void Pulse()
    {
        var previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class AdaptiveConcurrencyLease(AdaptiveConcurrencyController owner) : IAsyncDisposable
    {
        private AdaptiveConcurrencyController? _owner = owner;

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _owner, null)?.Release();
            return ValueTask.CompletedTask;
        }
    }
}
