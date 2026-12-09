using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

/// <summary>
/// Acquires and stages one verified viewer original. Cache and prefetch ownership
/// intentionally remain with the window until the next extraction step.
/// </summary>
internal sealed class GalleryViewerMediaSession
{
    private const long MaxOriginalBytes = 512L * 1024 * 1024;
    private readonly GallerySourceProviderRegistry _providers;
    private readonly IMediaFileStore _mediaFileStore;

    public GalleryViewerMediaSession(
        GallerySourceProviderRegistry providers,
        IMediaFileStore mediaFileStore)
    {
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _mediaFileStore = mediaFileStore ?? throw new ArgumentNullException(nameof(mediaFileStore));
    }

    public async Task<GalleryViewerOriginal> StageOriginalAsync(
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
                return new GalleryViewerOriginal(stagedLocal, IsLocal: true, localFile.IsSample);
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
                        return new GalleryViewerOriginal(staged, IsLocal: false, post.IsSample);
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
    bool IsSample);
