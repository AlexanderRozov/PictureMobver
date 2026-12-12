using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>Verified staged original acquired from a local indexed file or a gallery provider.</summary>
public sealed record GalleryViewerStagedOriginal(
    StagedMediaFile File,
    bool IsLocal,
    bool IsSample);

/// <summary>
/// Acquires one indexed viewer media item, validates/stages its bytes and applies the shared
/// transport failure classification and retry policy. Disk cache and decoded presentation remain
/// outside this service.
/// </summary>
public sealed class GalleryViewerMediaAcquisitionService
{
    private const long MaximumOriginalBytes = 512L * 1024 * 1024;
    private const int MaximumAttempts = 3;
    private readonly GallerySourceProviderRegistry _providers;
    private readonly IMediaFileStore _mediaFileStore;

    public GalleryViewerMediaAcquisitionService(
        GallerySourceProviderRegistry providers,
        IMediaFileStore mediaFileStore)
    {
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _mediaFileStore = mediaFileStore ?? throw new ArgumentNullException(nameof(mediaFileStore));
    }

    public async Task<GalleryViewerStagedOriginal> StageOriginalAsync(
        GalleryPost post,
        int mediaIndex,
        IReadOnlyDictionary<(string SourceId, long Id), LocalGalleryFile> localFiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(localFiles);
        if (mediaIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(mediaIndex));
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
                if (localInfo.Length > MaximumOriginalBytes)
                    throw new InvalidDataException("The local image exceeds the 512 MB viewer limit.");

                await using var localStream = new FileStream(
                    localFile.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var stagedLocal = await _mediaFileStore.StageAsync(
                    localStream, post.FileExtension, MaximumOriginalBytes, cancellationToken);
                return new GalleryViewerStagedOriginal(stagedLocal, true, localFile.IsSample);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // A stale or damaged indexed file must not prevent provider fallback.
                lastError = exception;
            }
        }

        var candidates = new List<Uri> { new(post.FileUrl, UriKind.Absolute) };
        var resolvedAlternates = false;

        for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var attempt = 1; attempt <= MaximumAttempts; attempt++)
            {
                try
                {
                    await using var source = candidateIndex == 0
                        ? await provider.OpenViewerReadAsync(post, mediaIndex, cancellationToken)
                        : await provider.OpenReadAsync(candidates[candidateIndex], cancellationToken);
                    var staged = await _mediaFileStore.StageAsync(
                        source, post.FileExtension, MaximumOriginalBytes, cancellationToken);
                    return new GalleryViewerStagedOriginal(staged, false, post.IsSample);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    lastError = exception;
                    var failure = DownloadFailureClassifier.Classify(exception, DownloadFailureStage.Transport);
                    if (!failure.IsRetryable || attempt == MaximumAttempts)
                        break;

                    var fallbackDelay = failure.Category == DownloadFailureCategory.RateLimited
                        ? TimeSpan.FromSeconds(Math.Min(2 * (1 << Math.Min(attempt - 1, 3)), 15))
                        : TimeSpan.FromMilliseconds(350 * attempt);
                    var delay = failure.GetRetryDelay(fallbackDelay, DateTimeOffset.UtcNow);
                    if (delay > TimeSpan.Zero)
                        await Task.Delay(delay, cancellationToken);
                }
            }

            if (candidateIndex == 0 && !resolvedAlternates &&
                lastError is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
            {
                resolvedAlternates = true;
                candidates.AddRange(await provider.ResolveOriginalMediaUrlsAsync(post, cancellationToken));
            }
        }

        throw lastError ?? new HttpRequestException("No usable original media URL was found.");
    }
}
