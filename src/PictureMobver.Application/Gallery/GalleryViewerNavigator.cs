namespace PictureMobver.Application.Gallery;

/// <summary>Where the viewer is: which post (gallery) and which image inside it.</summary>
public readonly record struct ViewerPosition(int PostIndex, int MediaIndex);

/// <summary>What a next/previous request should do.</summary>
public enum ViewerStep
{
    None,
    NextMedia,
    NextGallery,
    PreviousMedia,
    PreviousGallery
}

/// <summary>
/// UI-independent navigation state of the full-size viewer: a list of posts, each holding one or more
/// images. When the image count of a post is unknown the navigator keeps probing forward instead of
/// jumping to the next post.
/// </summary>
public sealed class GalleryViewerNavigator
{
    private int _postCount;
    private int _postIndex;
    private int _mediaIndex;
    private int _mediaCount = 1;

    public int PostCount { get => _postCount; set => _postCount = Math.Max(0, value); }
    public int PostIndex { get => _postIndex; set => _postIndex = value; }
    public int MediaIndex { get => _mediaIndex; set => _mediaIndex = value; }
    public int MediaCount { get => _mediaCount; set => _mediaCount = Math.Max(1, value); }
    public bool MediaCountKnown { get; set; } = true;

    public bool CanAdvanceMedia => !MediaCountKnown || MediaIndex + 1 < MediaCount;
    public bool CanGoPrevious => MediaIndex > 0 || PostIndex > 0;
    public bool CanGoNext => CanAdvanceMedia || PostIndex < PostCount - 1;

    public ViewerStep PlanNext() =>
        CanAdvanceMedia ? ViewerStep.NextMedia
        : PostIndex < PostCount - 1 ? ViewerStep.NextGallery
        : ViewerStep.None;

    public ViewerStep PlanPrevious() =>
        MediaIndex > 0 ? ViewerStep.PreviousMedia
        : PostIndex > 0 ? ViewerStep.PreviousGallery
        : ViewerStep.None;

    /// <summary>Applies the count reported by the provider and keeps the image index inside it.</summary>
    public void SetMediaCount(int? count)
    {
        if (!count.HasValue)
        {
            // An unknown total must not reset an already selected index. Keep the count display
            // neutral while allowing the viewer to probe the next indexed item.
            MediaCount = 1;
            MediaCountKnown = false;
            return;
        }

        MediaCount = count.Value;
        MediaCountKnown = true;
        MediaIndex = Math.Clamp(MediaIndex, 0, MediaCount - 1);
    }

    /// <summary>The provider said image <c>lastValidIndex + 1</c> does not exist: the post ends there.</summary>
    public void MarkMediaEnded(int lastValidIndex)
    {
        MediaCount = lastValidIndex + 1;
        MediaCountKnown = true;
        MediaIndex = Math.Max(0, lastValidIndex);
    }

    /// <summary>Moves to the first image of the neighbouring post. False when there is none.</summary>
    public bool TryMoveToGallery(int delta)
    {
        var next = PostIndex + delta;
        if (next < 0 || next >= PostCount) return false;
        PostIndex = next;
        MediaIndex = 0;
        return true;
    }

    /// <summary>The position that "next" leads to (used for prefetching), or null at the very end.</summary>
    public ViewerPosition? PeekNext()
    {
        var post = PostIndex;
        var media = MediaIndex + 1;
        // Only roll over to the next post when the total is known: an unknown total may still have
        // an image at this index, so probe it.
        if (MediaCountKnown && media >= MediaCount)
        {
            post++;
            media = 0;
        }
        return post >= PostCount ? null : new ViewerPosition(post, media);
    }
}
