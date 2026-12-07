using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>Consistent snapshot of the durable gallery queue and its local content index.</summary>
public sealed record GalleryDownloadQueueSnapshot(
    IReadOnlyList<GalleryDownloadQueueItem> Items,
    GalleryDownloadOrder QueueOrder,
    IReadOnlyDictionary<string, string> ContentHashes);
