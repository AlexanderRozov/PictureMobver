using PictureMobver.Core.Models;
using PictureMobver.Application.Results;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.Application.Gallery;

public sealed record PostDownloadResult(
    bool Succeeded,
    string? FilePath,
    int Attempts,
    string? Error,
    DownloadFailureCategory? FailureCategory = null,
    Error? ApplicationError = null)
{
    /// <summary>True when only a smaller sample could be saved (the file name carries the "_sample" suffix).</summary>
    public bool IsReducedQuality => Succeeded && GalleryFileNaming.IsSampleFile(FilePath);
}

/// <summary>
/// Downloads exactly one post. Retry decisions use the shared failure taxonomy; permanent
/// missing/rejected/local-storage failures are returned immediately instead of being retried.
/// </summary>
