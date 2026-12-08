using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>
/// Preserves a typed queue failure when it must cross a legacy exception-based API boundary.
/// </summary>
public sealed class GalleryDownloadQueueException : IOException
{
    public Error Failure { get; }

    public GalleryDownloadQueueException(Error failure)
        : base(failure?.Message ?? throw new ArgumentNullException(nameof(failure)))
    {
        Failure = failure;
    }
}
