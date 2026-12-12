using PictureMobver.Application.Results;

namespace PictureMobver.Application.Gallery.Download;

/// <summary>Preserves a typed queue failure when it crosses a legacy exception-based API boundary.</summary>
public sealed class GalleryDownloadQueueException : IOException
{
    public Error Failure { get; }

    public GalleryDownloadQueueException(Error failure)
        : base(failure?.Message ?? throw new ArgumentNullException(nameof(failure)))
    {
        Failure = failure;
    }
}
