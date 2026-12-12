using System.Net;
using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery.Download;

/// <summary>Provider-neutral transfer result with retry metadata.</summary>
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
