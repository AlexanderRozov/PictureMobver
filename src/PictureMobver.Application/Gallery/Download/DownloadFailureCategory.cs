namespace PictureMobver.Application.Gallery.Download;

public enum DownloadFailureCategory
{
    Transient,
    RateLimited,
    Missing,
    Rejected,
    LocalIo
}
