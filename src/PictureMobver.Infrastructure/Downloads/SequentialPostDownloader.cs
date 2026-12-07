using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Net;

namespace PictureMobver.Infrastructure.Downloads;

/// <summary>
/// Downloads exactly one post. Retry decisions use the shared failure taxonomy; permanent
/// missing/rejected/local-storage failures are returned immediately instead of being retried.
/// </summary>
public sealed class SequentialPostDownloader
{
    private readonly int _maxAttempts;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _attemptTimeout;

    public SequentialPostDownloader(
        int maxAttempts = 5,
        TimeSpan? retryDelay = null,
        TimeSpan? attemptTimeout = null)
    {
        _maxAttempts = maxAttempts;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
        _attemptTimeout = attemptTimeout ?? TimeSpan.FromSeconds(30);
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
            try
            {
                attemptCount++;

                // Report attempt
                attempts?.Report(new PostDownloadAttempt(attemptCount, _maxAttempts, lastError));

                // Use timeout for each attempt
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_attemptTimeout);

                string filePath;
                if (provider is IGallerySingleImageProvider singleImage)
                {
                    // Single image provider
                    var stream = await provider.OpenViewerReadAsync(post, timeoutCts.Token);
                    filePath = Path.Combine(destination, Guid.NewGuid().ToString());
                    using (stream)
                    using (var file = File.Create(filePath))
                    {
                        await stream.CopyToAsync(file, timeoutCts.Token);
                    }
                }
                else
                {
                    // Standard download
                    var stream = await provider.OpenReadAsync(
                        new Uri(post.FileUrl, UriKind.Absolute), timeoutCts.Token);
                    filePath = Path.Combine(destination, Guid.NewGuid().ToString());
                    using (stream)
                    using (var file = File.Create(filePath))
                    {
                        await stream.CopyToAsync(file, timeoutCts.Token);
                    }
                }

                return new PostDownloadResult(
                    Succeeded: true,
                    FilePath: filePath,
                    Attempts: attemptCount,
                    Error: null,
                    FailureCategory: null,
                    ApplicationError: null);
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Timeout, treat as transient and retry
                lastError = "Attempt timeout";
                failureCategory = DownloadFailureCategory.Transient;
                applicationError = new Error("timeout", "Download attempt timed out", ErrorKind.Transient);
            }
            catch (HttpRequestException ex)
            {
                lastError = ex.Message;

                // Check if it's a permanent failure
                if (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    failureCategory = DownloadFailureCategory.Missing;
                    applicationError = new Error("not_found", ex.Message, ErrorKind.NotFound);
                    break; // Don't retry
                }
                else if (ex.StatusCode == HttpStatusCode.Forbidden || ex.StatusCode == HttpStatusCode.Unauthorized)
                {
                    failureCategory = DownloadFailureCategory.Rejected;
                    applicationError = new Error("rejected", ex.Message, ErrorKind.Rejected);
                    break; // Don't retry
                }
                else
                {
                    // Transient error, retry
                    failureCategory = DownloadFailureCategory.Transient;
                    applicationError = new Error("transient", ex.Message, ErrorKind.Transient);
                }
            }
            catch (IOException ex)
            {
                lastError = ex.Message;
                failureCategory = DownloadFailureCategory.LocalIo;
                applicationError = new Error("io_error", ex.Message, ErrorKind.Storage);
                break; // Don't retry storage errors
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                failureCategory = DownloadFailureCategory.Transient;
                applicationError = new Error("unexpected", ex.Message, ErrorKind.Transient);
            }

            if (attemptCount < _maxAttempts && failureCategory == DownloadFailureCategory.Transient)
            {
                await Task.Delay(_retryDelay, cancellationToken);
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
