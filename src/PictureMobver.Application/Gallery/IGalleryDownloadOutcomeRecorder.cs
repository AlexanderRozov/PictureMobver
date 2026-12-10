using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>Application port for recording the durable outcome of any gallery download workflow.</summary>
public interface IGalleryDownloadOutcomeRecorder
{
    Task RecordAsync(
        string sourceId,
        long postId,
        int mediaIndex,
        GalleryOutcomeStatus status,
        string? filePath,
        string? error,
        CancellationToken cancellationToken = default);
}

public enum GalleryOutcomeStatus
{
    Success,
    Failed,
    Reduced
}
