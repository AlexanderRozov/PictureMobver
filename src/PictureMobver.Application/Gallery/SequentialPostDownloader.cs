using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>Reported before every attempt so the UI can show "attempt 3/5".</summary>
public sealed record PostDownloadAttempt(int Attempt, int MaxAttempts, string? PreviousError);

public sealed record PostDownloadResult(bool Succeeded, string? FilePath, int Attempts, string? Error)
{
    /// <summary>True when only a smaller sample could be saved (the file name carries the "_sample" suffix).</summary>
    public bool IsReducedQuality => Succeeded && GalleryFileNaming.IsSampleFile(FilePath);
}

/// <summary>
/// Downloads exactly one post. No queue, no concurrency slots, no background workers: the caller takes
/// a post, waits for this to finish, then moves to the next one. Failed attempts are retried after a
/// short pause; after the last attempt the failure is reported and the caller simply continues.
/// Files that already exist are skipped by the providers, which is what makes a rerun a "resume".
/// </summary>
public sealed class SequentialPostDownloader(
    int maxAttempts = SequentialPostDownloader.DefaultMaxAttempts,
    TimeSpan? retryDelay = null,
    TimeSpan? attemptTimeout = null)
{
    public const int DefaultMaxAttempts = 5;

    private readonly int _maxAttempts = Math.Max(1, maxAttempts);
    private readonly TimeSpan _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
    // Generous on purpose: single files can be large. A hung connection is still cut off eventually.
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
        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
            catch (Exception ex)
            {
                lastError = ex is OperationCanceledException
                    ? $"timed out after {_attemptTimeout.TotalMinutes:0} min"
                    : ex.Message;
            }

            if (attempt < _maxAttempts)
                await Task.Delay(_retryDelay, cancellationToken);
        }

        return new PostDownloadResult(false, null, _maxAttempts, lastError);
    }
}
