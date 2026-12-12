namespace PictureMobver.Application.Gallery.Download;

/// <summary>Resumable discovery identity and cursor for a Download All session.</summary>
public sealed class GalleryDownloadAllSession
{
    public bool Active { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? AdvancedQuery { get; set; }
    public List<string> SourceIds { get; set; } = [];
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}
