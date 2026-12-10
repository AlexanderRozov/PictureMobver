using PictureMobver.Application.Gallery;
using System.Text.Json.Serialization;

namespace PictureMobver.Infrastructure.Gallery;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GalleryBrowserSessionState))]
internal sealed partial class GalleryBrowserSessionJsonContext : JsonSerializerContext { }
