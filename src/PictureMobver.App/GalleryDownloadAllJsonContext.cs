using System.Text.Json.Serialization;

namespace PictureMobver.App;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GalleryDownloadAllSettings))]
internal sealed partial class GalleryDownloadAllJsonContext : JsonSerializerContext { }
