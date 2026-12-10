using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

public sealed record GallerySequentialLoadedMedia(
    string SourceId,
    long PostId,
    int MediaIndex,
    bool IsSample);

public sealed record GallerySequentialSaveResult(bool Succeeded, string? SavedPath);

/// <summary>
/// Applies the sequential per-media load, identity verification and save workflow.
/// The host callbacks are adapters for the viewer's existing decode and atomic-save pipeline.
/// </summary>
public sealed class GallerySequentialMediaProcessor
{
    public async Task<GallerySequentialMediaResult> ProcessAsync(
        GalleryPost post,
        int postIndex,
        int mediaIndex,
        Func<int, int, CancellationToken, Task> loadAsync,
        Func<GallerySequentialLoadedMedia?> getLoadedMedia,
        Func<CancellationToken, Task> saveAsync,
        Func<GallerySequentialSaveResult> getSaveResult,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(loadAsync);
        ArgumentNullException.ThrowIfNull(getLoadedMedia);
        ArgumentNullException.ThrowIfNull(saveAsync);
        ArgumentNullException.ThrowIfNull(getSaveResult);

        await loadAsync(postIndex, mediaIndex, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var loaded = getLoadedMedia();
        if (loaded is null ||
            !string.Equals(loaded.SourceId, post.SourceId, StringComparison.OrdinalIgnoreCase) ||
            loaded.PostId != post.Id ||
            loaded.MediaIndex != mediaIndex)
        {
            return GallerySequentialMediaResult.Failed("Media could not be loaded or verified.");
        }

        await saveAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var saved = getSaveResult();
        return saved.Succeeded
            ? GallerySequentialMediaResult.Success(saved.SavedPath, loaded.IsSample)
            : GallerySequentialMediaResult.Failed("The verified media could not be saved.");
    }
}
