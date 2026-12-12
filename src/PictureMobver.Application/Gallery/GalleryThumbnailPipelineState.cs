namespace PictureMobver.Application.Gallery;

/// <summary>
/// Owns the lifecycle of one gallery thumbnail pipeline generation. Background batches and
/// visible-window restoration are mutually exclusive and share one cancellation token.
/// </summary>
public sealed class GalleryThumbnailPipelineState : IDisposable
{
    private readonly object _sync = new();
    private CancellationTokenSource _cancellation = new();
    private int _generation;
    private bool _isBatchLoading;
    private bool _isRestoreLoading;
    private bool _isSuppressed;
    private bool _disposed;

    public int Generation { get { lock (_sync) return _generation; } }
    public bool IsBatchLoading { get { lock (_sync) return _isBatchLoading; } }
    public bool IsRestoreLoading { get { lock (_sync) return _isRestoreLoading; } }
    public bool IsSuppressed { get { lock (_sync) return _isSuppressed; } }
    public CancellationToken Token { get { lock (_sync) return _cancellation.Token; } }

    public int Restart()
    {
        CancellationTokenSource previous;
        int generation;
        lock (_sync)
        {
            ThrowIfDisposed();
            previous = _cancellation;
            _cancellation = new CancellationTokenSource();
            generation = ++_generation;
            _isBatchLoading = false;
            _isRestoreLoading = false;
            _isSuppressed = false;
        }

        CancelAndDispose(previous);
        return generation;
    }

    public bool TryBeginBatch(out int generation, out CancellationToken token) =>
        TryBegin(isBatch: true, out generation, out token);

    public bool TryBeginRestore(out int generation, out CancellationToken token) =>
        TryBegin(isBatch: false, out generation, out token);

    public void EndBatch(int generation)
    {
        lock (_sync)
        {
            if (generation == _generation)
                _isBatchLoading = false;
        }
    }

    public void EndRestore(int generation)
    {
        lock (_sync)
        {
            if (generation == _generation)
                _isRestoreLoading = false;
        }
    }

    public void Suppress()
    {
        CancellationTokenSource cancellation;
        lock (_sync)
        {
            if (_disposed || _isSuppressed)
                return;
            _isSuppressed = true;
            cancellation = _cancellation;
        }

        TryCancel(cancellation);
    }

    public void Cancel()
    {
        CancellationTokenSource cancellation;
        lock (_sync)
        {
            if (_disposed)
                return;
            cancellation = _cancellation;
            _isBatchLoading = false;
            _isRestoreLoading = false;
        }

        TryCancel(cancellation);
    }

    public void Dispose()
    {
        CancellationTokenSource cancellation;
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            cancellation = _cancellation;
            _isBatchLoading = false;
            _isRestoreLoading = false;
        }

        CancelAndDispose(cancellation);
    }

    private bool TryBegin(bool isBatch, out int generation, out CancellationToken token)
    {
        lock (_sync)
        {
            generation = _generation;
            if (_disposed)
            {
                token = default;
                return false;
            }

            token = _cancellation.Token;
            if (_isSuppressed || _isBatchLoading || _isRestoreLoading || token.IsCancellationRequested)
                return false;

            if (isBatch)
                _isBatchLoading = true;
            else
                _isRestoreLoading = true;
            return true;
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(GalleryThumbnailPipelineState));
    }

    private static void TryCancel(CancellationTokenSource cancellation)
    {
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // A concurrent restart/dispose already retired this generation.
        }
    }

    private static void CancelAndDispose(CancellationTokenSource cancellation)
    {
        try
        {
            TryCancel(cancellation);
        }
        finally
        {
            cancellation.Dispose();
        }
    }
}
