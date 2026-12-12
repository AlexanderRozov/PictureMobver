using System.Net;

namespace PictureMobver.Application.Gallery.Download;

/// <summary>HTTP failure with retry guidance supplied by the remote gallery API.</summary>
public sealed class GalleryHttpException : HttpRequestException
{
    public GalleryHttpException(
        string message,
        HttpStatusCode statusCode,
        TimeSpan? retryAfterDelay = null,
        DateTimeOffset? retryAfterDate = null)
        : base(message, null, statusCode)
    {
        RetryAfterDelay = retryAfterDelay;
        RetryAfterDate = retryAfterDate;
    }

    public TimeSpan? RetryAfterDelay { get; }
    public DateTimeOffset? RetryAfterDate { get; }
}
