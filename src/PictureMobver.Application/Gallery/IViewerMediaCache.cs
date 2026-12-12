namespace PictureMobver.Application.Gallery;

/// <summary>Application-facing contract for bounded staged-original cache residency.</summary>
public interface IViewerMediaCache : IAsyncDisposable
{
    long CurrentBytes { get; }
    int Count { get; }
    bool Contains(ViewerMediaCacheKey key);
    bool TryGet(ViewerMediaCacheKey key, out CachedViewerMedia media);
    Task StoreAsync(ViewerMediaCacheKey key, CachedViewerMedia media);
    Task SetActiveAsync(ViewerMediaCacheKey? key);
}

public readonly record struct ViewerMediaCacheKey(string SourceId, long PostId, int MediaIndex);

public sealed record CachedViewerMedia(StagedMediaFile File, bool IsLocal, bool IsSample);
