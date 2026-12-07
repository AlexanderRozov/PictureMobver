namespace PictureMobver.Infrastructure.Caching;

internal sealed record WeightedLruCacheEntry<TValue>(TValue Value, long Weight);
