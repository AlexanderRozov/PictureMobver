namespace PictureMobver.Application.Gallery;

/// <summary>Immutable progress snapshot published by a sequential gallery session.</summary>
public sealed record GallerySequentialProgress(
    bool IsPaused,
    bool IsStopped,
    bool IsCompleted,
    int SavedCount,
    int FailedCount,
    string? Message);
