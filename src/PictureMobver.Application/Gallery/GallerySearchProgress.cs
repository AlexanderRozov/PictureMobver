namespace PictureMobver.Application.Gallery;

/// <summary>Progress notification for one provider page range.</summary>
public sealed record GallerySearchProgress(
    string SourceId,
    string DisplayName,
    int FirstPage,
    int LastPage,
    int CollectedPosts);
