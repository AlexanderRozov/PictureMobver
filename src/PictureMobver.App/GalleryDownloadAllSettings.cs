using System.Text.Json.Serialization;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

/// <summary>Persisted UI state for "Download all": the download folder (asked once) and the running session.</summary>
internal sealed class GalleryDownloadAllSettings
{
    public string? Destination { get; set; }
    public string? Rule34ApiKey { get; set; }
    public string? Rule34UserId { get; set; }
    public int Lanes { get; set; } = 3;
    public List<string> DownloadExtensions { get; set; } = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff"];
    public List<string> IgnoredExtensions { get; set; } = [];
    public GalleryDownloadAllSession? Session { get; set; }
}
