namespace PictureMobver.Application.Gallery;

/// <summary>Result of processing one media item in the sequential gallery workflow.</summary>
public readonly record struct GallerySequentialMediaResult(
    bool Succeeded,
    string? SavedPath,
    bool IsSample,
    string? Error)
{
    public static GallerySequentialMediaResult Success(string? savedPath, bool isSample) =>
        new(true, savedPath, isSample, null);

    public static GallerySequentialMediaResult Failed(string error) =>
        new(false, null, false, error);
}
