using PictureMobver.Application.Caching;

namespace PictureMobver.Infrastructure.Caching;

/// <summary>Thread-safe byte-budgeted LRU cache. Values are evicted until the configured budget is met.</summary>
public sealed class WeightedLruCache<TKey, TValue> : IWeightedCache<TKey, TValue> where TKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, WeightedLruCacheEntry<TValue> Entry)>> _map = [];
    private readonly LinkedList<(TKey Key, WeightedLruCacheEntry<TValue> Entry)> _lru = [];
    private readonly long _capacity;
    private long _weight;

    public WeightedLruCache(long capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (!_map.TryGetValue(key, out var node)) { value = default!; return false; }
            _lru.Remove(node);
            _lru.AddFirst(node);
            value = node.Value.Entry.Value;
            return true;
        }
    }

    public void Set(TKey key, TValue value, long weight)
    {
        if (weight <= 0) throw new ArgumentOutOfRangeException(nameof(weight));
        lock (_gate)
        {
            RemoveCore(key);
            if (weight > _capacity) return;
            var entry = new WeightedLruCacheEntry<TValue>(value, weight);
            var node = _lru.AddFirst((key, entry));
            _map.Add(key, node);
            _weight += weight;
            while (_weight > _capacity && _lru.Last is { } last)
                RemoveCore(last.Value.Key);
        }
    }

    public bool Remove(TKey key)
    {
        lock (_gate) return RemoveCore(key);
    }

    /// <summary>Removes all cached entries without affecting the configured capacity.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _lru.Clear();
            _weight = 0;
        }
    }

    public long CurrentWeight
    {
        get { lock (_gate) return _weight; }
    }

    public long Capacity => _capacity;

    private bool RemoveCore(TKey key)
    {
        if (!_map.Remove(key, out var node)) return false;
        _lru.Remove(node);
        _weight -= node.Value.Entry.Weight;
        return true;
    }
}
