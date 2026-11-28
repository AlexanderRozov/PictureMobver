using PictureMobver.Core.Models;

namespace PictureMobver.Core.Services;

/// <summary>
/// Bounded in-memory window for very large collections. The UI requests adjacent pages
/// instead of requiring a fully materialized collection before the first image appears.
/// </summary>
public sealed class ImagePageBuffer
{
    private readonly int _pageSize;
    private readonly List<ImageAsset> _items = [];

    public ImagePageBuffer(int pageSize = 256)
    {
        if (pageSize < 16) throw new ArgumentOutOfRangeException(nameof(pageSize));
        _pageSize = pageSize;
    }

    public int Count => _items.Count;
    public IReadOnlyList<ImageAsset> Items => _items;

    public async Task<int> AppendAsync(IAsyncEnumerable<ImageAsset> source, CancellationToken cancellationToken = default)
    {
        var added = 0;
        await foreach (var item in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            _items.Add(item);
            added++;
            if (added >= _pageSize) break;
        }
        return added;
    }

    public void Replace(IEnumerable<ImageAsset> items)
    {
        _items.Clear();
        _items.AddRange(items.Take(_pageSize));
    }

    public void Clear() => _items.Clear();
}
