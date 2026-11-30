using PictureMobver.Core.Models;

namespace PictureMobver.Core.Services;

/// <summary>
/// Owns one async enumerator and keeps a bounded sliding window of assets.
/// Pages are appended without restarting the underlying source; old entries are evicted
/// when the configured memory window is exceeded.
/// </summary>
public sealed class ImagePageBuffer : IAsyncDisposable
{
    private readonly IAsyncEnumerator<ImageAsset> _enumerator;
    private readonly int _pageSize;
    private readonly int _capacity;
    private bool _completed;

    public ImagePageBuffer(
        IAsyncEnumerable<ImageAsset> source,
        int pageSize = 256,
        int maxBufferedItems = 2048,
        CancellationToken cancellationToken = default)
    {
        if (pageSize < 16) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (maxBufferedItems < pageSize) throw new ArgumentOutOfRangeException(nameof(maxBufferedItems));
        _pageSize = pageSize;
        _capacity = maxBufferedItems;
        _enumerator = source.GetAsyncEnumerator(cancellationToken);
    }

    public List<ImageAsset> Items { get; } = [];
    public long StartIndex { get; private set; }
    public bool IsCompleted => _completed;

    public async Task<int> LoadNextPageAsync(CancellationToken cancellationToken = default)
    {
        if (_completed) return 0;
        var added = 0;
        while (added < _pageSize)
        {
            if (!await _enumerator.MoveNextAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false))
            {
                _completed = true;
                break;
            }

            Items.Add(_enumerator.Current);
            added++;
            if (Items.Count > _capacity)
            {
                var excess = Items.Count - _capacity;
                Items.RemoveRange(0, excess);
                StartIndex += excess;
            }
        }
        return added;
    }

    public ValueTask DisposeAsync() => _enumerator.DisposeAsync();
}
