using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Caching;

namespace PictureMobver.App;

/// <summary>
/// Owns viewer-original acquisition, disk-cache residency and next-item prefetch.
/// It deliberately does not own decoded Avalonia bitmaps or animation state.
/// </summary>
internal sealed class GalleryViewerMediaSession : IAsyncDisposable
{
    private const long MaxOriginalBytes = 512L * 1024 * 1024;
    private readonly GallerySourceProviderRegistry _providers;
    private readonly IMediaFileStore _mediaFileStore;
    private readonly ViewerMediaDiskCache _cache;

    public GalleryViewerMediaSession(
        GallerySourceProviderRegistry providers,
        IMediaFileStore mediaFileStore,
        ViewerMediaDiskCache cache)
    {
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _mediaFileStore = mediaFileStore ?? throw new ArgumentNullException(nameof(mediaFileStore));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    public async Task<GalleryViewerOriginal> LoadOriginalAsync(
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles,
        bool useCache,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(localFiles);
        cancellationToken.ThrowIfCancellationRequested();

        var cacheKey = new ViewerMediaCacheKey(post.SourceId, post.Id, mediaIndex);
        if (useCache && _cache.TryGet(cacheKey, out var cached))
        {
            await _cache.SetActiveAsync(cacheKey);
            cancellationToken.ThrowIfCancellationRequested();
            return new GalleryViewerOriginal(cached.File, cached.IsLocal, cached.IsSample, IsCached: true, CacheHit: true);
        }

        var original = await StageOriginalAsync(post, mediaIndex, localFiles, cancellationToken);
        if (!useCache)
            return new GalleryViewerOriginal(original.File, original.IsLocal, original.IsSample, IsCached: false, CacheHit: false);

        try
        {
            await _cache.StoreAsync(cacheKey, new CachedViewerMedia(original.File, original.IsLocal, original.IsSample));
            await _cache.SetActiveAsync(cacheKey);
            return new GalleryViewerOriginal(original.File, original.IsLocal, original.IsSample, IsCached: true, CacheHit: false);
        }
        catch
        {
            // StoreAsync may have committed the entry before a later cleanup operation failed.
            if (!_cache.Contains(cacheKey))
                await _mediaFileStore.DeleteStagedAsync(original.File.Path);
            throw;
        }
    }

    public async Task<StagedMediaFile?> PrefetchNextAsync(
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(localFiles);
        cancellationToken.ThrowIfCancellationRequested();

        var cacheKey = new ViewerMediaCacheKey(post.SourceId, post.Id, mediaIndex);
        if (_cache.TryGet(cacheKey, out _))
            return null;

        var provider = _providers.GetRequired(post.SourceId);
        var mediaCount = await provider.GetViewerMediaCountOrSingleAsync(post, cancellationToken);
        // A known total bounds the prefetch; an unknown total means "try it".
        if (mediaCount.HasValue && mediaIndex >= Math.Max(1, mediaCount.Value))
            return null;
        if (_cache.TryGet(cacheKey, out _))
            return null;

        var original = await StageOriginalAsync(post, mediaIndex, localFiles, cancellationToken);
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

    public Task SetActiveAsync(GalleryPost post, int mediaIndex) =>
        _cache.SetActiveAsync(new ViewerMediaCacheKey(post.SourceId, post.Id, mediaIndex));

    public Task ClearActiveAsync() => _cache.SetActiveAsync(null);

    public bool Contains(GalleryPost post, int mediaIndex) =>
        _cache.Contains(new ViewerMediaCacheKey(post.SourceId, post.Id, mediaIndex));

    public ValueTask DisposeAsync() => _cache.DisposeAsync();

    private async Task<GalleryViewerOriginal> StageOriginalAsync(
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(localFiles);
        cancellationToken.ThrowIfCancellationRequested();

        var provider = _providers.GetRequired(post.SourceId);
        Exception? lastError = null;

        if (mediaIndex == 0 &&
            localFiles.TryGetValue((post.SourceId, post.Id), out var localFile) &&
            File.Exists(localFile.Path))
        {
            try
            {
                var localInfo = new FileInfo(localFile.Path);
                if (localInfo.Length > MaxOriginalBytes)
                    throw new InvalidDataException("The local image exceeds the 512 MB viewer limit.");

                await using var localStream = new FileStream(localFile.Path, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var stagedLocal = await _mediaFileStore.StageAsync(
                    localStream, post.FileExtension, MaxOriginalBytes, cancellationToken);
                return new GalleryViewerOriginal(stagedLocal, true, localFile.IsSample, IsCached: false, CacheHit: false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A stale or damaged indexed file must not prevent a provider fallback.
                lastError = ex;
            }
        }

        var candidates = new List<Uri> { new(post.FileUrl, UriKind.Absolute) };
        var resolvedAlternates = false;

        for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                for (var attempt = 1; attempt <= 3; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        await using var source = candidateIndex == 0
                            ? await provider.OpenViewerMediaAsync(post, mediaIndex, cancellationToken)
                            : await provider.OpenReadAsync(candidates[candidateIndex], cancellationToken);
                        var staged = await _mediaFileStore.StageAsync(
                            source, post.FileExtension, MaxOriginalBytes, cancellationToken);
                        return new GalleryViewerOriginal(staged, false, post.IsSample, IsCached: false, CacheHit: false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (IsRetryableViewerError(ex) && attempt < 3)
                    {
                        lastError = ex;
                        await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt), cancellationToken);
                    }
                }
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                lastError = ex;
                if (!resolvedAlternates)
                {
                    resolvedAlternates = true;
                    candidates.AddRange(await provider.ResolveOriginalMediaUrlsAsync(post, cancellationToken));
                }
            }
        }

        throw lastError ?? new HttpRequestException("No usable original media URL was found.");
    }

    private static bool IsRetryableViewerError(Exception error)
    {
        if (error is InvalidDataException dataError &&
            dataError.Message.Contains("512 MB", StringComparison.OrdinalIgnoreCase))
            return false;

        if (error is HttpRequestException httpError)
        {
            var status = (int?)httpError.StatusCode;
            return status is null or 408 or 429 or >= 500;
        }

        return error is IOException or TimeoutException;
    }
}

internal sealed record GalleryViewerOriginal(
    StagedMediaFile File,
    bool IsLocal,
    bool IsSample,
    bool IsCached,
    bool CacheHit);
