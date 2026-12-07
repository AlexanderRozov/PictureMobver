using System.Net;
using System.Runtime.ExceptionServices;
using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery;

public enum DownloadFailureCategory
{
    Transient,
    RateLimited,
    Missing,
    Rejected,
    LocalIo
}

public enum DownloadFailureStage
{
    Unknown,
    Transport,
    Validation,
    LocalStorage
}

public sealed record DownloadFailureInfo(
    DownloadFailureCategory Category,
    TimeSpan? RetryAfterDelay,
    DateTimeOffset? RetryAfterDate,
    string Message)
{
    public bool IsRetryable =>
        Category is DownloadFailureCategory.Transient or DownloadFailureCategory.RateLimited;

    public Error ToError() => Category switch
    {
        DownloadFailureCategory.Transient => Error.Transient("download.transient", Message),
        DownloadFailureCategory.RateLimited => Error.RateLimited("download.rate_limited", Message),
        DownloadFailureCategory.Missing => Error.NotFound("download.not_found", Message),
        DownloadFailureCategory.Rejected => new Error("download.rejected", Message, ErrorKind.Rejected),
        DownloadFailureCategory.LocalIo => Error.Storage("download.storage", Message),
        _ => new Error("download.unexpected", Message, ErrorKind.Unexpected)
    };

    public TimeSpan GetRetryDelay(TimeSpan fallback, DateTimeOffset nowUtc)
    {
        if (RetryAfterDate.HasValue)
            return RetryAfterDate.Value > nowUtc ? RetryAfterDate.Value - nowUtc : TimeSpan.Zero;
        return RetryAfterDelay ?? fallback;
    }
}

/// <summary>Single failure taxonomy shared by sequential and queued gallery downloads.</summary>
public static class DownloadFailureClassifier
{
    public static DownloadFailureInfo Classify(
        Exception exception,
        DownloadFailureStage stage = DownloadFailureStage.Unknown)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is OperationCanceledException)
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
            throw new InvalidOperationException("Unreachable cancellation classification path.");
        }

        if (exception is GalleryHttpException galleryHttp)
            return ClassifyHttp(galleryHttp.StatusCode, galleryHttp.RetryAfterDelay,
                galleryHttp.RetryAfterDate, galleryHttp.Message);

        if (exception is HttpRequestException http)
            return ClassifyHttp(http.StatusCode, null, null, http.Message);

        if (exception is InvalidDataException)
            return new(DownloadFailureCategory.Rejected, null, null, exception.Message);

        if (exception is UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException)
            return new(DownloadFailureCategory.LocalIo, null, null, exception.Message);

        if (exception is IOException io)
        {
            if (stage == DownloadFailureStage.LocalStorage || IsKnownLocalIo(io))
                return new(DownloadFailureCategory.LocalIo, null, null, io.Message);
            return new(DownloadFailureCategory.Transient, null, null, io.Message);
        }

        if (exception is TimeoutException)
            return new(DownloadFailureCategory.Transient, null, null, exception.Message);

        return new(DownloadFailureCategory.Rejected, null, null, exception.Message);
    }

    private static DownloadFailureInfo ClassifyHttp(
        HttpStatusCode? statusCode,
        TimeSpan? retryAfterDelay,
        DateTimeOffset? retryAfterDate,
        string message)
    {
        if (statusCode is null)
            return new(DownloadFailureCategory.Transient, retryAfterDelay, retryAfterDate, message);

        var status = (int)statusCode.Value;
        var category = status switch
        {
            404 or 410 => DownloadFailureCategory.Missing,
            429 or 509 => DownloadFailureCategory.RateLimited,
            408 or 425 or >= 500 => DownloadFailureCategory.Transient,
            _ => DownloadFailureCategory.Rejected
        };
        return new(category, retryAfterDelay, retryAfterDate, message);
    }

    private static bool IsKnownLocalIo(IOException exception)
    {
        var nativeCode = exception.HResult & 0xFFFF;
        return nativeCode is 2 or 3 or 5 or 13 or 28 or 36 or 39 or 112 or 206;
    }
}

