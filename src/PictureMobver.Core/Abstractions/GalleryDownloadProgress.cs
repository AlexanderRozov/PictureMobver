using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

public sealed record GalleryDownloadProgress(long BytesReceived, long? TotalBytes, double BytesPerSecond, string? SourceId = null, long? PostId = null, bool IsCompleted = false);

/// <summary>Optional provider capability for reporting per-file download progress.</summary>
