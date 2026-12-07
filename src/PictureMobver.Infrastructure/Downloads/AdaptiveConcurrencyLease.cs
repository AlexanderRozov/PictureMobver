namespace PictureMobver.Infrastructure.Downloads;

internal sealed class AdaptiveConcurrencyLease(AdaptiveConcurrencyController owner) : IAsyncDisposable
{
    private AdaptiveConcurrencyController? _owner = owner;

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _owner, null)?.Release();
        return ValueTask.CompletedTask;
    }
}
