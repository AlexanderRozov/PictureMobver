namespace PictureMobver.Infrastructure.Sources;

internal sealed record SearchPageCacheEntry(string Html, DateTimeOffset FetchedAt);
