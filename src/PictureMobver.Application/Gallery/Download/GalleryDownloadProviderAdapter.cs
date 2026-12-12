using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery.Download;

/// <summary>
/// Executes one provider transfer attempt and converts exceptions into a shared typed outcome.
/// Provider transport remains behind IGallerySourceProvider.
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
            string path;
            if (provider.Capabilities.SupportsResumableDownloads)
            {
                path = await provider.DownloadResumableAsync(
                    post, destinationDirectory, progress, cancellationToken);
            }
            else if (provider.Capabilities.SupportsSingleImageDownload)
            {
                path = await provider.DownloadSingleImageAsync(post, destinationDirectory, cancellationToken);
            }
            else
            {
                path = await provider.DownloadAsync(post, destinationDirectory, cancellationToken);
            }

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
