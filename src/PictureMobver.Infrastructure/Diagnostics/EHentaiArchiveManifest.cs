namespace PictureMobver.Infrastructure.Diagnostics;

internal sealed record EHentaiArchiveManifest(
    string Source,
    long GalleryId,
    string GalleryUrl,
    int? ExpectedImages,
    int ProcessedImages,
    int LastProcessedIndex,
    bool Completed,
    DateTimeOffset UpdatedAtUtc);
