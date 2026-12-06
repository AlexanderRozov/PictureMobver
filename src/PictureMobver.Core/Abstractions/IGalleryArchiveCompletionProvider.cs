using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Verifies whether a directory-based gallery archive is complete enough to skip in the durable queue.</summary>
public interface IGalleryArchiveCompletionProvider
{
    bool IsArchiveDownloadComplete(GalleryPost post, string destinationDirectory);
}
