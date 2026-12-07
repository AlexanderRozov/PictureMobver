using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery;

/// <summary>Reported before every attempt so the UI can show "attempt 3/5".</summary>
public sealed record PostDownloadAttempt(int Attempt, int MaxAttempts, string? PreviousError);

public sealed record PostDownloadResult(
    bool Succeeded,
    string? FilePath,
    int Attempts,
    string? Error,
    DownloadFailureCategory? FailureCategory = null,
    Error? ApplicationError = null)
{
    /// <summary>True when only a smaller sample could be saved (the file name carries the "_sample" suffix).</summary>
    public bool IsReducedQuality => Succeeded && GalleryFileNaming.IsSampleFile(FilePath);
}

/// <summary>
/// Downloads exactly one post. Retry decisions use the shared failure taxonomy; permanent
/// missing/rejected/local-storage failures are returned immediately instead of being retried.
/// </summary>
public sealed class SequentialPostDownloader(
    int maxAttempts = SequentialPostDownloader.DefaultMaxAttempts,
    TimeSpan? retryDelay = null,
    TimeSpan? attemptTimeout = null)
{
    public const int DefaultMaxAttempts = 5;

    private readonly int _maxAttempts = Math.Max(1, maxAttempts);
    private readonly TimeSpan _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
    private readonly TimeSpan _attemptTimeout = attemptTimeout ?? TimeSpan.FromMinutes(15);

    public async Task<PostDownloadResult> DownloadAsync(
        IGallerySourceProvider provider,
        GalleryPost post,
        string destinationDirectory,
        IProgress<PostDownloadAttempt>? progress = null,
        CancellationToken cancellationToken = default,
        IProgress<GalleryDownloadProgress>? transferProgress = null)
    {
        string? lastError = null;
        DownloadFailureCategory? lastCategory = null;
        var attemptsMade = 0;
        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attemptsMade = attempt;
            progress?.Report(new PostDownloadAttempt(attempt, _maxAttempts, lastError));

            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCancellation.CancelAfter(_attemptTimeout);
            try
            {
                var path = provider is IGallerySingleImageProvider singleImage
                    ? await singleImage.DownloadSingleImageAsync(post, destinationDirectory, attemptCancellation.Token)
                    : provider is IResumableGalleryDownloadProvider resumableProvider &&
                      resumableProvider.SupportsResumableTransfer
                        ? await resumableProvider.DownloadResumableAsync(post, destinationDirectory, transferProgress, attemptCancellation.Token)
                        : provider is IGalleryProgressSourceProvider progressProvider
                            ? await progressProvider.DownloadWithProgressAsync(post, destinationDirectory, transferProgress, attemptCancellation.Token)
                            : await provider.DownloadAsync(post, destinationDirectory, attemptCancellation.Token);
                return new PostDownloadResult(true, path, attempt, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (attemptCancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                var timeout = new TimeoutException($"Download attempt timed out after {_attemptTimeout.TotalMinutes:0} min.");
                var failure = DownloadFailureClassifier.Classify(timeout, DownloadFailureStage.Transport);
                lastError = failure.Message;
                lastCategory = failure.Category;
                if (attempt == _maxAttempts) break;
                var fallbackDelay = TimeSpan.FromMilliseconds(
                    _retryDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt - 1, 4)));
                var delay = failure.GetRetryDelay(fallbackDelay, DateTimeOffset.UtcNow);
                if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
            }
            catch (Exception ex)
            {
                var failure = DownloadFailureClassifier.Classify(ex, DownloadFailureStage.Transport);
                lastError = failure.Message;
                lastCategory = failure.Category;

                if (!failure.IsRetryable || attempt == _maxAttempts)
                    break;

                var fallbackDelay = TimeSpan.FromMilliseconds(
                    _retryDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt - 1, 4)));
                var delay = failure.GetRetryDelay(fallbackDelay, DateTimeOffset.UtcNow);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken);
            }
        }

        var finalError = lastCategory.HasValue
            ? new DownloadFailureInfo(lastCategory.Value, null, null, lastError ?? "Download failed.").ToError()
            : new Error("download.failed", lastError ?? "Download failed.", ErrorKind.Unexpected);
        return new PostDownloadResult(false, null,
            attemptsMade, lastError, lastCategory, finalError);
    }
}
