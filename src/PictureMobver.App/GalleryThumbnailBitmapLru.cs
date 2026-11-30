using Avalonia.Media.Imaging;

namespace PictureMobver.App;

/// <summary>
/// LRU residency manager for decoded Avalonia thumbnail bitmaps. Eviction releases the
/// bitmap held by the gallery item; the compressed bytes may still be available in the
/// separate byte-bounded cache and can be decoded again when the item becomes visible.
/// </summary>
public sealed class GalleryThumbnailBitmapLru
{
    private sealed record Entry(GalleryPostPreview Item, long Weight);

    private readonly object _gate = new();
    private readonly long _capacityBytes;
    private readonly LinkedList<Entry> _lru = [];
    private readonly Dictionary<GalleryPostPreview, LinkedListNode<Entry>> _nodes = [];
    private long _currentWeight;

    public GalleryThumbnailBitmapLru(long capacityBytes)
    {
        if (capacityBytes <= 0) throw new ArgumentOutOfRangeException(nameof(capacityBytes));
        _capacityBytes = capacityBytes;
    }

    public long CurrentWeight
    {
        get { lock (_gate) return _currentWeight; }
    }

    public long CapacityBytes => _capacityBytes;

    public void Touch(GalleryPostPreview item)
    {
        var bitmap = item.Thumbnail;
        if (bitmap is null) return;

        var pixelSize = bitmap.PixelSize;
        var weight = Math.Max(1L, (long)pixelSize.Width * pixelSize.Height * 4L);
        lock (_gate)
        {
            if (_nodes.Remove(item, out var existing))
            {
                _lru.Remove(existing);
                _currentWeight -= existing.Value.Weight;
            }

            if (weight > _capacityBytes)
            {
                item.ReleaseThumbnail();
                item.ThumbnailFailed = true;
                return;
            }

            var node = _lru.AddLast(new Entry(item, weight));
            _nodes[item] = node;
            _currentWeight += weight;

            while (_currentWeight > _capacityBytes && _lru.First is { } leastRecent)
            {
                _lru.RemoveFirst();
                _nodes.Remove(leastRecent.Value.Item);
                _currentWeight -= leastRecent.Value.Weight;
                leastRecent.Value.Item.ReleaseThumbnail();
            }
        }
    }

    public void Remove(GalleryPostPreview item)
    {
        lock (_gate)
        {
            if (!_nodes.Remove(item, out var node)) return;
            _lru.Remove(node);
            _currentWeight -= node.Value.Weight;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            foreach (var entry in _lru)
                entry.Item.ReleaseThumbnail();
            _lru.Clear();
            _nodes.Clear();
            _currentWeight = 0;
        }
    }
}
