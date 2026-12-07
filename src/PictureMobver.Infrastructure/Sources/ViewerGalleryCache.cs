namespace PictureMobver.Infrastructure.Sources;

internal sealed class ViewerGalleryCache
{
    public List<string> ImagePageUrls { get; } = [];
    public HashSet<string> ImagePageUrlSet { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> VisitedGalleryPageUrls { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? NextGalleryPageUrl { get; set; }
    public int? ExpectedCount { get; set; }
    public bool IsComplete { get; set; }
}
