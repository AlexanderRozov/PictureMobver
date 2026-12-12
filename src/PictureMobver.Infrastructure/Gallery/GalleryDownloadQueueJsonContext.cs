using System.Text.Json.Serialization;
using PictureMobver.Core.Models;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.Infrastructure.Downloads;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<GalleryDownloadQueueItem>))]
[JsonSerializable(typeof(GalleryPost))]
internal partial class GalleryDownloadQueueJsonContext : JsonSerializerContext
{
}
