using System.Net;
using System.Runtime.ExceptionServices;
using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery;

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
