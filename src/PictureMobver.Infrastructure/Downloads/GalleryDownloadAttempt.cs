using System.Net;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Downloads;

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
