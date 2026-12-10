using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Caching;
using Microsoft.Extensions.Logging;

namespace PictureMobver.App;

/// <summary>
/// Coordinates viewer original acquisition, provider media counts, disk-cache residency,
/// and next-item prefetch. It never owns decoded Avalonia bitmaps or animation state.
/// </summary>
internal sealed class GalleryViewerMediaSession : IAsyncDisposable
{
    private readonly GallerySourceProviderRegistry _providers;
    private readonly IMediaFileStore _mediaFileStore;
    private readonly ViewerMediaDiskCache _cache;
    private readonly GalleryViewerMediaAcquisitionService _acquisition;
    private readonly ILogger? _logger;
    private CancellationTokenSource? _prefetchCancellation;
    private Task<StagedMediaFile?> _prefetchTask = Task.FromResult<StagedMediaFile?>(null);
    private bool _disposed;

    public GalleryViewerMediaSession(
        GallerySourceProviderRegistry providers,
        IMediaFileStore mediaFileStore,
        ViewerMediaDiskCache cache,
        ILogger? logger = null)
    {
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _mediaFileStore = mediaFileStore ?? throw new ArgumentNullException(nameof(mediaFileStore));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger;
        _acquisition = new GalleryViewerMediaAcquisitionService(_providers, _mediaFileStore);
    }

    public async Task<GalleryViewerMediaLoadResult> LoadOriginalAsync(
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles,
        bool useCache,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(localFiles);
        cancellationToken.ThrowIfCancellationRequested();

        int? mediaCount = null;
        try
        {
            await PrepareForLoadAsync(useCache);
            var provider = _providers.GetRequired(post.SourceId);
            mediaCount = await provider.GetViewerMediaCountOrSingleAsync(post, cancellationToken);
            var original = await LoadOriginalCoreAsync(post, mediaIndex, localFiles, useCache, cancellationToken);
            return new GalleryViewerMediaLoadResult(mediaCount, original, IsOutOfRange: false, Error: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger?.LogDebug(exception,
                "Viewer original acquisition failed. Source={SourceId} PostId={PostId} MediaIndex={MediaIndex}",
                post.SourceId, post.Id, mediaIndex);
            return new GalleryViewerMediaLoadResult(
                mediaCount,
                Original: null,
                IsOutOfRange: IsViewerOutOfRange(exception),
                Error: exception.Message);
        }
    }

    public Task<StagedMediaFile?> StartPrefetchNextAsync(
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(localFiles);
        if (_disposed) return Task.FromResult<StagedMediaFile?>(null);

        _prefetchCancellation?.Cancel();
        var previousTask = _prefetchTask;
        _prefetchCancellation?.Dispose();
        _prefetchCancellation = new CancellationTokenSource();
        var token = _prefetchCancellation.Token;
        _prefetchTask = RunPrefetchAfterAsync(previousTask, post, mediaIndex, localFiles, token);
        return _prefetchTask;
    }

    private async Task PrepareForLoadAsync(bool useCache)
    {
        _prefetchCancellation?.Cancel();
        try { await _prefetchTask; }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            _logger?.LogDebug(exception, "Previous viewer prefetch ended with an error.");
        }
        _prefetchCancellation?.Dispose();
        _prefetchCancellation = null;
        _prefetchTask = Task.FromResult<StagedMediaFile?>(null);

        if (useCache)
            await _cache.SetActiveAsync(null);
    }

    private async Task<GalleryViewerOriginal> LoadOriginalCoreAsync(
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles,
        bool useCache,
        CancellationToken cancellationToken)
    {
        var cacheKey = new ViewerMediaCacheKey(post.SourceId, post.Id, mediaIndex);
        if (useCache && _cache.TryGet(cacheKey, out var cached))
        {
            await _cache.SetActiveAsync(cacheKey);
            cancellationToken.ThrowIfCancellationRequested();
            return new GalleryViewerOriginal(cached.File, cached.IsLocal, cached.IsSample,
                IsCached: true, CacheHit: true);
        }

        var original = await _acquisition.StageOriginalAsync(post, mediaIndex, localFiles, cancellationToken);
        if (!useCache)
            return new GalleryViewerOriginal(original.File, original.IsLocal, original.IsSample,
                IsCached: false, CacheHit: false);

        try
        {
            await _cache.StoreAsync(cacheKey,
                new CachedViewerMedia(original.File, original.IsLocal, original.IsSample));
            await _cache.SetActiveAsync(cacheKey);
            return new GalleryViewerOriginal(original.File, original.IsLocal, original.IsSample,
                IsCached: true, CacheHit: false);
        }
        catch
        {
            if (!_cache.Contains(cacheKey))
                await _mediaFileStore.DeleteStagedAsync(original.File.Path);
            throw;
        }
    }

    private async Task<StagedMediaFile?> RunPrefetchAfterAsync(
        Task previousTask,
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles,
        CancellationToken cancellationToken)
    {
        try { await previousTask; }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            _logger?.LogDebug(exception, "Previous viewer prefetch ended with an error.");
        }

        if (cancellationToken.IsCancellationRequested) return null;
        return await PrefetchNextCoreAsync(post, mediaIndex, localFiles, cancellationToken);
    }

    private async Task<StagedMediaFile?> PrefetchNextCoreAsync(
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheKey = new ViewerMediaCacheKey(post.SourceId, post.Id, mediaIndex);
            if (_cache.TryGet(cacheKey, out _)) return null;

            var provider = _providers.GetRequired(post.SourceId);
            var mediaCount = await provider.GetViewerMediaCountAsync(post, cancellationToken);
            if (mediaCount.HasValue && mediaIndex >= Math.Max(1, mediaCount.Value))
                return null;
            if (_cache.TryGet(cacheKey, out _)) return null;

            var original = await _acquisition.StageOriginalAsync(post, mediaIndex, localFiles, cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _cache.StoreAsync(cacheKey,
                    new CachedViewerMedia(original.File, original.IsLocal, original.IsSample));
                return original.File;
            }
            catch
            {
                if (!_cache.Contains(cacheKey))
                    await _mediaFileStore.DeleteStagedAsync(original.File.Path);
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger?.LogDebug("Viewer media prefetch cancelled.");
            return null;
        }
        catch (Exception exception)
        {
            _logger?.LogDebug(exception,
                "Viewer media prefetch failed; it will load on demand. Source={SourceId} PostId={PostId} MediaIndex={MediaIndex}",
                post.SourceId, post.Id, mediaIndex);
            return null;
        }
    }

    private static bool IsViewerOutOfRange(Exception error) =>
        error is ArgumentOutOfRangeException ||
        (error is InvalidDataException &&
         error.Message.Contains("no image at index", StringComparison.OrdinalIgnoreCase));

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _prefetchCancellation?.Cancel();
        try { await _prefetchTask; }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        _prefetchCancellation?.Dispose();
        _prefetchCancellation = null;
        await _cache.DisposeAsync();
    }
}

internal sealed record GalleryViewerMediaLoadResult(
    int? MediaCount,
    GalleryViewerOriginal? Original,
    bool IsOutOfRange,
    string? Error);

internal sealed record GalleryViewerOriginal(
    StagedMediaFile File,
    bool IsLocal,
    bool IsSample,
    bool IsCached,
    bool CacheHit);
