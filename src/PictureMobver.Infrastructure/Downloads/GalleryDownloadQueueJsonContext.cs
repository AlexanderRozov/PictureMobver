using System.Text.Json.Serialization;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Downloads;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<GalleryDownloadQueueItem>))]
[JsonSerializable(typeof(GalleryPost))]
internal partial class GalleryDownloadQueueJsonContext : JsonSerializerContext
{
}
