using PictureMobver.Core.Models;
using PictureMobver.Application.Sources;
using System.Net;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.Application.Gallery;

/// <summary>Executes a provider search with shared cancellation and transient-failure retry policy.</summary>
public sealed class SearchGalleryPageUseCase
{
    private const int MaximumAttempts = 3;
    private readonly GallerySourceProviderRegistry _providers;
    private readonly TimeSpan _requestTimeout;

    public SearchGalleryPageUseCase(
        GallerySourceProviderRegistry providers,
        TimeSpan? requestTimeout = null)
    {
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(25);
        if (_requestTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
    }

    public async Task<GallerySearchPage> ExecuteAsync(
        string sourceId,
        GallerySearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(request);
        var provider = _providers.GetRequired(sourceId);
        Exception? lastError = null;

        for (var attempt = 1; attempt <= MaximumAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestTimeout.CancelAfter(_requestTimeout);
            try
            {
                return await provider.SearchAsync(request, requestTimeout.Token);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new TimeoutException(
                    $"{provider.DisplayName} page {request.Page} did not respond within {_requestTimeout.TotalSeconds:0.#} seconds.",
                    ex);
                if (attempt == MaximumAttempts)
                    throw new IOException(
                        $"Could not read page {request.Page} from {provider.DisplayName} after {MaximumAttempts} timed-out attempts.",
                        lastError);
            }
            catch (HttpRequestException ex) when (IsTransient(ex) && attempt < MaximumAttempts)
            {
                lastError = ex;
            }
            catch (IOException ex) when (attempt < MaximumAttempts)
            {
                lastError = ex;
            }
            catch (TimeoutException ex) when (attempt < MaximumAttempts)
            {
                lastError = ex;
            }
            
            var delay = GetRetryDelay(lastError!, attempt);
            await Task.Delay(delay, cancellationToken);
        }

        throw new IOException(
            $"Could not read page {request.Page} from {provider.DisplayName} after {MaximumAttempts} attempts.",
            lastError);
    }

    private static bool IsTransient(HttpRequestException exception) =>
        exception.StatusCode is null ||
        exception.StatusCode == HttpStatusCode.RequestTimeout ||
        exception.StatusCode == HttpStatusCode.TooManyRequests ||
        exception.StatusCode is { } statusCode && (int)statusCode >= 500;

    private static TimeSpan GetRetryDelay(Exception exception, int attempt)
    {
        if (exception is TimeoutException)
            return TimeSpan.FromMilliseconds(250 * attempt);

        if (exception is GalleryHttpException galleryError)
        {
            if (galleryError.RetryAfterDelay is { } delay && delay >= TimeSpan.Zero)
                return delay;
            if (galleryError.RetryAfterDate is { } date)
            {
                var remaining = date - DateTimeOffset.UtcNow;
                if (remaining > TimeSpan.Zero)
                    return remaining;
            }
        }

        return TimeSpan.FromMilliseconds(750 * attempt);
    }
}
