using Microsoft.Extensions.Logging;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery.Download;

/// <summary>
/// Runs pending queue items, applies retry and adaptive concurrency policies, and records
/// durable outcomes. Queue storage and filesystem operations are supplied through ports.
/// </summary>
public sealed class GalleryDownloadQueueProcessor
{
    private readonly IGalleryDownloadQueueState _state;
    private readonly IGalleryFileHashService _fileHashService;
    private readonly IGalleryDownloadOutcomeRecorder _outcomes;
    private readonly GalleryDownloadProviderAdapter _providerAdapter;
    private readonly ILogger _logger;
    private readonly Dictionary<string, AdaptiveConcurrencyController> _controllers =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly AdaptiveConcurrencyController _globalDownloadController =
        new(initialLimit: 3, maximumLimit: 3);

    public GalleryDownloadQueueProcessor(
        IGalleryDownloadQueueState state,
        IGalleryFileHashService fileHashService,
        IGalleryDownloadOutcomeRecorder outcomes,
        GalleryDownloadProviderAdapter providerAdapter,
        ILogger logger)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _fileHashService = fileHashService ?? throw new ArgumentNullException(nameof(fileHashService));
        _outcomes = outcomes ?? throw new ArgumentNullException(nameof(outcomes));
        _providerAdapter = providerAdapter ?? throw new ArgumentNullException(nameof(providerAdapter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task ProcessPendingAsync(
        IGallerySourceProvider provider,
        CancellationToken cancellationToken = default,
        IProgress<GalleryDownloadProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var controller = GetController(provider.SourceId);
        var pendingAtStart = _state.Items.Count(item =>
            item.SourceId.Equals(provider.SourceId, StringComparison.OrdinalIgnoreCase) &&
            item.Status is GalleryDownloadStatus.Pending or GalleryDownloadStatus.Downloading);
        _logger.LogInformation("Gallery queue processing started. Source={SourceId} Pending={PendingCount}",
            provider.SourceId, pendingAtStart);

        try
        {
            await Task.WhenAll(Enumerable.Range(0, 3)
                .Select(_ => ProcessPendingWorkerAsync(provider, controller, cancellationToken, progress)));
            var completed = _state.Items.Count(item =>
                item.SourceId.Equals(provider.SourceId, StringComparison.OrdinalIgnoreCase) &&
                item.Status == GalleryDownloadStatus.Completed);
            var failed = _state.Items.Count(item =>
                item.SourceId.Equals(provider.SourceId, StringComparison.OrdinalIgnoreCase) &&
                item.Status is GalleryDownloadStatus.Failed or GalleryDownloadStatus.Unavailable);
            _logger.LogInformation("Gallery queue processing finished. Source={SourceId} Completed={CompletedCount} Failed={FailedCount}",
                provider.SourceId, completed, failed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Gallery queue processing paused. Source={SourceId}", provider.SourceId);
            throw;
        }
    }

    public (int Current, int Maximum, int Active) GetConcurrencyStatus() =>
        (_globalDownloadController.CurrentLimit,
            _globalDownloadController.MaximumLimit,
            _globalDownloadController.ActiveCount);

    public ValueTask<IAsyncDisposable> AcquireProviderRequestAsync(
        string sourceId,
        CancellationToken cancellationToken = default) =>
        GetController(sourceId).AcquireAsync(cancellationToken);

    public void ReportProviderRequestSuccess(string sourceId) =>
        GetController(sourceId).ReportSuccess();

    public void ReportProviderRequestFailure(string sourceId, bool rateLimited = false) =>
        GetController(sourceId).ReportFailure(rateLimited);

    private async Task ProcessPendingWorkerAsync(
        IGallerySourceProvider provider,
        AdaptiveConcurrencyController controller,
        CancellationToken cancellationToken,
        IProgress<GalleryDownloadProgress>? progress)
    {
        while (true)
        {
            var item = await _state.DequeueNextAsync(provider.SourceId, cancellationToken);
            if (item is null)
                return;

            using var logScope = _logger.BeginScope(new Dictionary<string, object?>
            {
                ["CorrelationId"] = Guid.NewGuid().ToString("N"),
                ["SourceId"] = item.SourceId,
                ["PostId"] = item.PostId
            });

            try
            {
                var existingPathResult = _state.FindExistingDownloadedPath(provider, item);
                if (existingPathResult.IsFailure)
                {
                    var localFileError = existingPathResult.Error!;
                    var failureUpdate = await _state.UpdateAsync(
                        item,
                        current => current with
                        {
                            Status = GalleryDownloadStatus.Failed,
                            Error = localFileError.Message
                        },
                        CancellationToken.None);
                    if (failureUpdate.IsFailure)
                    {
                        _logger.LogError(
                            "Could not persist local file check failure. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode}",
                            item.SourceId, item.PostId, failureUpdate.Error!.Code);
                        return;
                    }

                    await RecordOutcomeSafelyAsync(
                        item, null, GalleryOutcomeStatus.Failed, localFileError.Message, CancellationToken.None);
                    _logger.LogError(
                        "Could not inspect an existing gallery file; provider download was not started. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode} Error={Error}",
                        item.SourceId, item.PostId, localFileError.Code, localFileError.Message);
                    continue;
                }

                var existingPath = existingPathResult.Value;
                if (existingPath is not null)
                {
                    var updateResult_local = await _state.UpdateAsync(item, current => current with
                    {
                        Status = GalleryDownloadStatus.Completed,
                        DownloadedPath = existingPath,
                        Error = "Already present in destination; reused local file."
                    }, cancellationToken);
                    if (updateResult_local.IsFailure)
                    {
                        _logger.LogError(
                            "Could not persist reused gallery file state. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode} Error={Error}",
                            item.SourceId, item.PostId, updateResult_local.Error!.Code, updateResult_local.Error.Message);
                        return;
                    }

                    await RecordOutcomeSafelyAsync(item, existingPath,
                        GalleryFileNaming.IsSampleFile(existingPath)
                            ? GalleryOutcomeStatus.Reduced
                            : GalleryOutcomeStatus.Success, null, cancellationToken);
                    progress?.Report(new GalleryDownloadProgress(
                        item.Post.FileSize ?? 0, item.Post.FileSize, 0, item.SourceId, item.PostId, true));
                    continue;
                }

                progress?.Report(new GalleryDownloadProgress(0, item.Post.FileSize, 0, item.SourceId, item.PostId));
                var downloadResult = await DownloadWithRetriesAsync(
                    provider, item, controller, progress, cancellationToken);
                if (downloadResult.IsFailure)
                {
                    var failure = downloadResult.Error!;
                    var unavailable = failure.Kind == ErrorKind.NotFound;
                    var message = unavailable
                        ? $"Remote media is unavailable: {failure.Message}. URL: {item.Post.FileUrl}"
                        : failure.Message;

                    var updateFailureResult = await _state.UpdateAsync(item, current => current with
                    {
                        Status = unavailable ? GalleryDownloadStatus.Unavailable : GalleryDownloadStatus.Failed,
                        Error = message
                    }, CancellationToken.None);
                    if (updateFailureResult.IsFailure)
                    {
                        _logger.LogError(
                            "Could not persist gallery download failure state. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode} Error={Error}",
                            item.SourceId, item.PostId, updateFailureResult.Error!.Code, updateFailureResult.Error.Message);
                        return;
                    }

                    await RecordOutcomeSafelyAsync(
                        item, null, GalleryOutcomeStatus.Failed, message, CancellationToken.None);

                    if (unavailable)
                        _logger.LogWarning("Gallery media unavailable. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode}",
                            item.SourceId, item.PostId, failure.Code);
                    else
                        _logger.LogError("Gallery media download failed. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode} Error={Error}",
                            item.SourceId, item.PostId, failure.Code, failure.Message);

                    continue;
                }

                var path = downloadResult.Value!;
                var hashResult = await _fileHashService.ComputeSha256Async(path, cancellationToken);
                var hash = hashResult.IsSuccess ? hashResult.Value : null;
                string? duplicateOfPath = null;

                if (hash is not null)
                {
                    duplicateOfPath = await _state.RegisterContentHashAsync(hash, path, cancellationToken);
                }
                else
                {
                    _logger.LogWarning(
                        "Downloaded file is present, but its content hash could not be calculated. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode} Error={Error}",
                        item.SourceId, item.PostId, hashResult.Error!.Code, hashResult.Error.Message);
                }

                // A local hash/read failure does not invalidate a completed network transfer.
                var updateResult = await _state.UpdateAsync(item, current => current with
                {
                    Status = GalleryDownloadStatus.Completed,
                    DownloadedPath = path,
                    Error = hash is null
                        ? $"Downloaded; local integrity check failed: {hashResult.Error!.Message}"
                        : duplicateOfPath is null
                            ? null
                            : $"Duplicate content of {Path.GetFileName(duplicateOfPath)}; both files were retained."
                }, cancellationToken);
                if (updateResult.IsFailure)
                {
                    _logger.LogError(
                        "Downloaded file is present, but queue state could not be persisted. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode} Error={Error}",
                        item.SourceId, item.PostId, updateResult.Error!.Code, updateResult.Error.Message);
                    return;
                }

                if (hash is not null)
                {
                    var hashPersistenceResult = await _state.PersistHashAsync(hash, path, cancellationToken);
                    if (hashPersistenceResult.IsFailure)
                    {
                        _logger.LogWarning(
                            "Could not persist gallery content hash; it will be rebuilt during queue recovery. Source={SourceId} PostId={PostId} ErrorCode={ErrorCode} Error={Error}",
                            item.SourceId, item.PostId,
                            hashPersistenceResult.Error!.Code, hashPersistenceResult.Error.Message);
                    }

                    await RecordOutcomeSafelyAsync(item, path,
                        GalleryFileNaming.IsSampleFile(path)
                            ? GalleryOutcomeStatus.Reduced
                            : GalleryOutcomeStatus.Success, null, cancellationToken);
                }

                progress?.Report(new GalleryDownloadProgress(
                    item.Post.FileSize ?? 0, item.Post.FileSize, 0, item.SourceId, item.PostId, true));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                var pauseResult = await _state.UpdateAsync(
                    item, current => current with { Status = GalleryDownloadStatus.Pending, Error = "Paused." },
                    CancellationToken.None);
                if (pauseResult.IsFailure)
                    _logger.LogError(
                        "Could not persist paused gallery queue state. Source={SourceId} PostId={PostId} Error={Error}",
                        item.SourceId, item.PostId, pauseResult.Error!.Message);
                throw;
            }
            catch (Exception exception)
            {
                var failureUpdate = await _state.UpdateAsync(
                    item, current => current with { Status = GalleryDownloadStatus.Failed, Error = exception.Message },
                    CancellationToken.None);
                if (failureUpdate.IsFailure)
                {
                    _logger.LogError(
                        "Could not persist gallery queue failure state. Source={SourceId} PostId={PostId} Error={Error}",
                        item.SourceId, item.PostId, failureUpdate.Error!.Message);
                    return;
                }

                await RecordOutcomeSafelyAsync(
                    item, null, GalleryOutcomeStatus.Failed, exception.Message, CancellationToken.None);
                _logger.LogError(exception, "Gallery queue processing failed. Source={SourceId} PostId={PostId}",
                    item.SourceId, item.PostId);
            }
        }
    }

    private async Task RecordOutcomeSafelyAsync(
        GalleryDownloadQueueItem item,
        string? path,
        GalleryOutcomeStatus status,
        string? error,
        CancellationToken cancellationToken)
    {
        try
        {
            await _outcomes.RecordAsync(
                item.SourceId, item.PostId, 0, status, path, error, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception,
                "Could not write gallery download outcome. Source={SourceId} PostId={PostId}",
                item.SourceId, item.PostId);
        }
    }

    private async Task<Result<string>> DownloadWithRetriesAsync(
        IGallerySourceProvider provider,
        GalleryDownloadQueueItem item,
        AdaptiveConcurrencyController controller,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            await using var lease = await controller.AcquireAsync(cancellationToken);
            await using var globalLease = await _globalDownloadController.AcquireAsync(cancellationToken);
            var downloadAttempt = await _providerAdapter.DownloadAsync(
                provider, item.Post, item.DestinationDirectory, progress, cancellationToken);
            if (downloadAttempt.Result.IsSuccess)
            {
                controller.ReportSuccess();
                return downloadAttempt.Result;
            }

            var failure = downloadAttempt.FailureInfo!;
            if (!failure.IsRetryable || attempt == maxAttempts)
            {
                if (failure.IsRetryable)
                    controller.ReportFailure(failure.Category == DownloadFailureCategory.RateLimited);
                return downloadAttempt.Result;
            }

            controller.ReportFailure(failure.Category == DownloadFailureCategory.RateLimited);
            // Release both concurrency slots while waiting for the shared retry policy.
            await globalLease.DisposeAsync();
            await lease.DisposeAsync();
            var fallbackDelay = GetRetryDelay(attempt, downloadAttempt.StatusCode);
            var delay = failure.GetRetryDelay(fallbackDelay, DateTimeOffset.UtcNow);
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken);
        }

        return Result<string>.Failure(
            Error.Transient("download.retry_exhausted", "Download retry loop exited without a result."));
    }

    private AdaptiveConcurrencyController GetController(string sourceId)
    {
        lock (_controllers)
        {
            if (_controllers.TryGetValue(sourceId, out var existing))
                return existing;

            const int maximum = 3;
            const int initial = 3;
            return _controllers[sourceId] = new AdaptiveConcurrencyController(initial, maximum);
        }
    }

    private static TimeSpan GetRetryDelay(int attempt, System.Net.HttpStatusCode? statusCode)
    {
        var seconds = statusCode == System.Net.HttpStatusCode.TooManyRequests
            ? Math.Min(2 * (1 << Math.Min(attempt - 1, 3)), 15)
            : Math.Min(1 * (1 << Math.Min(attempt - 1, 3)), 8);
        return TimeSpan.FromSeconds(seconds);
    }
}
