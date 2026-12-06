using PictureMobver.Core.Models;

namespace PictureMobver.Application.Gallery;

/// <summary>Immutable identity and verified staged-file metadata for one gallery media item.</summary>
public sealed record LoadedMedia(
    GalleryPost Post,
    int MediaIndex,
    int MediaCount,
    string StagedFilePath,
    long ByteLength,
    string Sha256,
    string Extension,
    bool IsSample);
