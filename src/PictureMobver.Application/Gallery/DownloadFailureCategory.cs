namespace PictureMobver.Application.Gallery;

public enum DownloadFailureCategory
{
    Transient,
    RateLimited,
    Missing,
    Rejected,
    LocalIo
}
