using PictureMobver.Core.Models;

namespace PictureMobver.Core.Services;

/// <summary>
/// Owns a single async enumerator and loads bounded pages without restarting a scan.
/// The UI can request the next page when the user approaches the end of the loaded window.
/// </summary>
public sealed class ImagePageBuffer : IAsyncDisposable
{
    private readonly IAsyncEnumerator<ImageAsset> _enumerator;
    private readonly int _pageSize;
    private bool _completed;

    public ImagePageBuffer(IAsyncEnumerable<ImageAsset> source, int pageSize = 256, CancellationToken cancellationToken = default)
    {
        if (pageSize < 16) throw new ArgumentOutOfRangeException(nameof(pageSize));
        _pageSize = pageSize;
        _enumerator = source.GetAsyncEnumerator(cancellationToken);
    }

    public List<ImageAsset> Items { get; } = [];
    public bool IsCompleted => _completed;

    public async Task<int> LoadNextPageAsync(CancellationToken cancellationToken = default)
    {
        if (_completed) return 0;
        var added = 0;
        while (added < _pageSize && await _enumerator.MoveNextAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false))
        {
            Items.Add(_enumerator.Current);
            added++;
        }
        if (added < _pageSize) _completed = true;
        return added;
    }

    public ValueTask DisposeAsync() => _enumerator.DisposeAsync();
}
