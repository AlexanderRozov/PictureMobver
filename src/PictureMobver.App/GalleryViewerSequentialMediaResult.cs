namespace PictureMobver.App;

internal readonly record struct GalleryViewerSequentialMediaResult(
    bool Succeeded, string? SavedPath, bool IsSample, string? Error)
{
    public static GalleryViewerSequentialMediaResult Success(string? savedPath, bool isSample) =>
        new(true, savedPath, isSample, null);

    public static GalleryViewerSequentialMediaResult Failed(string error) =>
        new(false, null, false, error);
}
