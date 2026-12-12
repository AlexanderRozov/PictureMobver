using PictureMobver.Core.Models;

namespace PictureMobver.Application.Imaging;

/// <summary>
/// Decodes encoded image files into bounded, UI-neutral pixel buffers.
/// Implementations own the imaging backend and must not expose backend types.
/// </summary>
public interface IImageFilePreviewDecoder
{
    Task<ImagePreview> DecodeFileAsync(
        string path,
        int maxWidth,
        int maxHeight,
        CancellationToken cancellationToken = default);

    Task<ImagePreview> DecodeAsync(
        ReadOnlyMemory<byte> encodedImage,
        int maxWidth,
        int maxHeight,
        CancellationToken cancellationToken = default);
}
