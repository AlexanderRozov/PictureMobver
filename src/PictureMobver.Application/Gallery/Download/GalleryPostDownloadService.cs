using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery.Download;

/// <summary>
/// Executes one gallery-post download with the shared failure taxonomy and retry policy.
/// Provider-specific transport and file writing remain behind IGallerySourceProvider.
/// </summary>
public sealed class GalleryPostDownloadService
{
    private readonly int _maxAttempts;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _attemptTimeout;
    private readonly GalleryDownloadProviderAdapter _providerAdapter;

    public GalleryPostDownloadService(
        int maxAttempts = 5,
        TimeSpan? retryDelay = null,
        TimeSpan? attemptTimeout = null,
        GalleryDownloadProviderAdapter? providerAdapter = null)
    {
        _maxAttempts = maxAttempts;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
        _attemptTimeout = attemptTimeout ?? TimeSpan.FromSeconds(30);
        _providerAdapter = providerAdapter ?? new GalleryDownloadProviderAdapter();
    }

    public async Task<PostDownloadResult> DownloadAsync(
        IGallerySourceProvider provider,
        GalleryPost post,
        string destination,
        IProgress<PostDownloadAttempt>? attempts = null,
        CancellationToken cancellationToken = default,
        IProgress<GalleryDownloadProgress>? transfer = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        int attemptCount = 0;
        string? lastError = null;
        Error? applicationError = null;
        DownloadFailureCategory? failureCategory = null;

        while (attemptCount < _maxAttempts)
        {
            var retryDelay = _retryDelay;
            try
            {
                attemptCount++;
                attempts?.Report(new PostDownloadAttempt(attemptCount, _maxAttempts, lastError));

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_attemptTimeout);

                var transferAttempt = await _providerAdapter.DownloadAsync(
                    provider, post, destination, transfer, timeoutCts.Token);
                if (transferAttempt.Result.IsSuccess)
                {
                    return new PostDownloadResult(
                        Succeeded: true,
                        FilePath: transferAttempt.Result.Value,
                        Attempts: attemptCount,
                        Error: null,
                        FailureCategory: null,
                        ApplicationError: null);
                }

                var failure = transferAttempt.FailureInfo!;

                // Preserve permanent HTTP semantics even if an adapter supplied a generic
                // transient classification. A missing media resource must never be retried.
                if (transferAttempt.StatusCode is
                    System.Net.HttpStatusCode.NotFound or
                    System.Net.HttpStatusCode.Gone)
                {
                    failure = failure with
                    {
                        Category = DownloadFailureCategory.Missing
                    };
                }

                lastError = failure.Message;
                failureCategory = failure.Category;

                // Keep the public application error synchronized with the final
                // normalized failure category (including the HTTP 404/410 override).
                applicationError = failure.ToError();

                var retryFallback = failure.Category == DownloadFailureCategory.RateLimited
                    ? TimeSpan.FromSeconds(Math.Min(2 * (1 << Math.Min(attemptCount - 1, 3)), 15))
                    : _retryDelay;
                retryDelay = failure.GetRetryDelay(retryFallback, DateTimeOffset.UtcNow);

            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lastError = "Attempt timeout";
                failureCategory = DownloadFailureCategory.Transient;
                applicationError = new Error("timeout", "Download attempt timed out", ErrorKind.Transient);
            }
            catch (Exception exception)
            {
                lastError = exception.Message;
                failureCategory = DownloadFailureCategory.Transient;
                applicationError = new Error("timeout_or_transport", exception.Message, ErrorKind.Transient);
            }

            // Only transient and rate-limited failures are eligible for another attempt.
            // Permanent failures must exit the loop instead of calling the provider again.
            if (failureCategory is not (
                DownloadFailureCategory.Transient or DownloadFailureCategory.RateLimited))
            {
                break;
            }

            if (attemptCount < _maxAttempts)
            {
                await Task.Delay(retryDelay, cancellationToken);
            }
        }

        return new PostDownloadResult(
            Succeeded: false,
            FilePath: null,
            Attempts: attemptCount,
            Error: lastError,
            FailureCategory: failureCategory,
            ApplicationError: applicationError);
    }
}
