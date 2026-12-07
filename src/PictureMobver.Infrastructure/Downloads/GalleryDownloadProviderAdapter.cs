using System.Net;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Downloads;

/// <summary>
/// Compatibility adapter around the legacy exception-based gallery provider contracts.
/// Provider implementations remain unchanged while the application-facing queue consumes typed outcomes.
/// </summary>
public sealed class GalleryDownloadProviderAdapter
{
    public async Task<GalleryDownloadAttempt> DownloadAsync(
        IGallerySourceProvider provider,
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(post);

        try
        {
            var path = provider is IResumableGalleryDownloadProvider resumableProvider &&
                       resumableProvider.SupportsResumableTransfer
                ? await resumableProvider.DownloadResumableAsync(
                    post, destinationDirectory, progress, cancellationToken)
                : provider is IGalleryProgressSourceProvider progressProvider
                    ? await progressProvider.DownloadWithProgressAsync(
                        post, destinationDirectory, progress, cancellationToken)
                    : await provider.DownloadAsync(post, destinationDirectory, cancellationToken);

            return GalleryDownloadAttempt.Success(path);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            var failure = DownloadFailureClassifier.Classify(
                exception, DownloadFailureStage.Transport);
            var statusCode = exception switch
            {
                GalleryHttpException galleryHttp => galleryHttp.StatusCode,
                HttpRequestException http => http.StatusCode,
                _ => null
            };
            return GalleryDownloadAttempt.Failure(failure, statusCode);
        }
    }
}

/// <summary>
/// Keeps retry metadata alongside the provider-neutral result so Retry-After remains available
/// to the queue without leaking provider exceptions through its workflow.
/// </summary>
public sealed record GalleryDownloadAttempt(
    Result<string> Result,
    DownloadFailureInfo? FailureInfo,
    HttpStatusCode? StatusCode)
{
    public static GalleryDownloadAttempt Success(string path) =>
        new(Result<string>.Success(path), null, null);

    public static GalleryDownloadAttempt Failure(DownloadFailureInfo failure, HttpStatusCode? statusCode = null) =>
        new(Result<string>.Failure(failure.ToError()), failure, statusCode);
}
