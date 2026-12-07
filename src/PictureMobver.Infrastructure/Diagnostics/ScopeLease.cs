namespace PictureMobver.Infrastructure.Diagnostics;

internal sealed class ScopeLease(JsonLineFileLoggerProvider owner, ScopeNode node) : IDisposable
{
    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        owner.EndScope(node);
    }
}
