using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>
/// Immutable identity and verified source bytes for one gallery media item.
/// Presentation code must pass this value to saving instead of re-reading mutable selection fields.
/// </summary>
public sealed record LoadedMedia(
    GalleryPost Post,
    int MediaIndex,
    int MediaCount,
    ReadOnlyMemory<byte> EncodedBytes,
    string Sha256,
    string Extension,
    bool IsSample)
{
    public long ByteLength => EncodedBytes.Length;
}
