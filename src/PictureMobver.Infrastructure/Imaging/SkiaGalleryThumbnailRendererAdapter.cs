using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Imaging;

/// <summary>Adapts the Skia thumbnail renderer to the application preview contract.</summary>
public sealed class SkiaGalleryThumbnailRendererAdapter : IGalleryThumbnailRenderer
{
    public ImagePreview DecodePreview(Stream stream, int maxWidth, int maxHeight) =>
        SkiaGalleryThumbnailRenderer.DecodePreview(stream, maxWidth, maxHeight);

    public ImagePreview DecodeGalleryTile(Stream stream, int tileSize = 360) =>
        SkiaGalleryThumbnailRenderer.DecodeGalleryTile(stream, tileSize);
}
