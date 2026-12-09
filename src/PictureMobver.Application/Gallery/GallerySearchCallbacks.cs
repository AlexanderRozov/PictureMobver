using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>
/// Host-supplied hooks for streaming discovery. Every hook is optional and AOT-safe;
/// no reflection or dynamic dispatch is involved.
/// </summary>
public sealed record GallerySearchCallbacks
{
    /// <summary>Waits while the user paused discovery. Called before and after each page batch.</summary>
    public Func<CancellationToken, ValueTask>? WaitWhilePaused { get; init; }

    /// <summary>Called for every accepted (not excluded) post as soon as it is discovered.</summary>
    public Func<GalleryPost, int, CancellationToken, ValueTask>? OnPostDiscovered { get; init; }

    /// <summary>
    /// Called after a page batch has been merged. The middle argument is the number of
    /// previously collected posts, which lets hosts keep large-result estimates cumulative.
    /// </summary>
    public Func<GallerySearchPage, int, CancellationToken, ValueTask>? OnPageMerged { get; init; }

    /// <summary>Reports provider/page progress so the host can render a status line.</summary>
    public Action<GallerySearchProgress>? OnProgress { get; init; }

    /// <summary>
    /// Called as soon as an individual page request completes, even when an earlier page
    /// in the same concurrent batch is still pending. This lets the host show live totals
    /// and page-response progress instead of waiting for Task.WhenAll.
    /// </summary>
    public Action<GallerySearchPageProgress>? OnPageCompleted { get; init; }

    /// <summary>Returns true when the host pipeline has reached its image limit mid-search.</summary>
    public Func<bool>? HasReachedImageLimit { get; init; }
}
