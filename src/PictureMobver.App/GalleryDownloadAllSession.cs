using System.Text.Json.Serialization;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

internal sealed class GalleryDownloadAllSession
{
    public bool Active { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? AdvancedQuery { get; set; }
    public List<string> SourceIds { get; set; } = [];
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}
