namespace PictureMobver.Application.Gallery.Download;

/// <summary>Consistent snapshot of the durable gallery queue and its local content index.</summary>
public sealed record GalleryDownloadQueueSnapshot(
    IReadOnlyList<GalleryDownloadQueueItem> Items,
    GalleryDownloadOrder QueueOrder,
    IReadOnlyDictionary<string, string> ContentHashes);
