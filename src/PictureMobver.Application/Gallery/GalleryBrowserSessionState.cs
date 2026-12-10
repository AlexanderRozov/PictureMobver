namespace PictureMobver.Application.Gallery;

/// <summary>Persisted search, filtering, scroll and thumbnail-pipeline state for the gallery browser.</summary>
public sealed class GalleryBrowserSessionState
{
    public List<string> SelectedSources { get; set; } = [];
    public List<string> IncludedTags { get; set; } = [];
    public List<string> ExcludedTags { get; set; } = [];
    public string AdvancedQuery { get; set; } = string.Empty;
    public int Page { get; set; } = 1;
    public int ThumbnailNextIndex { get; set; }
    public double ScrollOffset { get; set; }
    public bool AllowLargeResultThumbnails { get; set; }
    public bool BackgroundThumbnailLoading { get; set; } = true;
    public int ThumbnailConcurrency { get; set; } = 4;
    public bool IsPaused { get; set; }
    public int LoadedThumbnailCount { get; set; }
    public int ThumbnailErrorCount { get; set; }
}
