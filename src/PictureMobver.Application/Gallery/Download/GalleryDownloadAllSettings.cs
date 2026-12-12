namespace PictureMobver.Application.Gallery.Download;

/// <summary>Persisted settings and resumable session for the Download All workflow.</summary>
public sealed class GalleryDownloadAllSettings
{
    public string? Destination { get; set; }
    public string? Rule34ApiKey { get; set; }
    public string? Rule34UserId { get; set; }
    public int Lanes { get; set; } = 3;
    public List<string> DownloadExtensions { get; set; } =
        [".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff"];
    public List<string> IgnoredExtensions { get; set; } = [];
    public GalleryDownloadAllSession? Session { get; set; }
}
