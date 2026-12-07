namespace PictureMobver.Infrastructure.Downloads;

internal sealed class AdaptiveConcurrencyLease : IAsyncDisposable
{
    private AdaptiveConcurrencyController? _owner;

    public AdaptiveConcurrencyLease(AdaptiveConcurrencyController owner)
    {
        _owner = owner;
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _owner, null)?.Release();
        return ValueTask.CompletedTask;
    }
}
