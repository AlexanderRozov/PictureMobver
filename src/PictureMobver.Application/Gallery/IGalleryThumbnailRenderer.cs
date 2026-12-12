using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>Decodes and composes bounded gallery previews without exposing Skia or Avalonia types.</summary>
public interface IGalleryThumbnailRenderer
{
    ImagePreview DecodePreview(Stream stream, int maxWidth, int maxHeight);
    ImagePreview DecodeGalleryTile(Stream stream, int tileSize = 360);
}
