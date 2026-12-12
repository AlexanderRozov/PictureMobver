namespace PictureMobver.Application.Caching;

/// <summary>Bounded cache contract used by application and presentation workflows.</summary>
public interface IWeightedCache<TKey, TValue> where TKey : notnull
{
    bool TryGet(TKey key, out TValue value);
    void Set(TKey key, TValue value, long weight);
    bool Remove(TKey key);
    void Clear();
    long CurrentWeight { get; }
    long Capacity { get; }
}
