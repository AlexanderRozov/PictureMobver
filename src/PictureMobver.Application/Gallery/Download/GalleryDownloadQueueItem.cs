using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery.Download;

public sealed record GalleryDownloadQueueItem(
    string SourceId,
    long PostId,
    GalleryPost Post,
    string DestinationDirectory,
    GalleryDownloadStatus Status,
    string? DownloadedPath,
    string? Error,
    DateTimeOffset AddedAtUtc)
{
    public string DisplayLabel => $"{SourceId} #{PostId} · {Status}" +
        (string.IsNullOrWhiteSpace(Error) ? string.Empty : $" · {Error}");
}
