using System.Text.Json.Serialization;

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

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PictureMobverLogRecord))]
[JsonSerializable(typeof(EHentaiArchiveManifest))]
internal partial class EHentaiArchiveManifestJsonContext : JsonSerializerContext { }
