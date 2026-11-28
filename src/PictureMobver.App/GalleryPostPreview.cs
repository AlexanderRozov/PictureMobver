using Avalonia.Media.Imaging;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.App;

// UI-only wrapper keeps Avalonia Bitmap types out of the Core and Infrastructure layers.
public sealed class GalleryPostPreview : IDisposable
{
    public GalleryPost Post { get; }
    public string DisplayTitle => Post.DisplayTitle;
    public string TagText => Post.TagText;
    public Bitmap? Thumbnail { get; set; }

    public GalleryPostPreview(GalleryPost post) => Post = post;

    public void Dispose()
    {
        Thumbnail?.Dispose();
        Thumbnail = null;
    }
}
