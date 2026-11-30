using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Decodes a bounded preview without exposing a UI-framework bitmap to the domain.</summary>
public interface IImagePreviewProvider
{
    Task<ImagePreview> LoadAsync(ImageAsset asset, int maxWidth, int maxHeight, CancellationToken cancellationToken = default);
}
