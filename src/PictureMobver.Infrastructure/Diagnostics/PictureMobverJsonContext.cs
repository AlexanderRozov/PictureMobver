using System.Text.Json.Serialization;

namespace PictureMobver.Infrastructure.Diagnostics;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PictureMobverLogRecord))]
[JsonSerializable(typeof(EHentaiArchiveManifest))]
internal partial class PictureMobverJsonContext : JsonSerializerContext { }
