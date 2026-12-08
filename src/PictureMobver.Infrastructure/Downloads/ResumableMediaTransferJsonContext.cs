using System.Text.Json.Serialization;

namespace PictureMobver.Infrastructure.Downloads;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ResumableMediaTransferCheckpoint))]
internal sealed partial class ResumableMediaTransferJsonContext : JsonSerializerContext { }
