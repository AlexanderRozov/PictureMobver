using PictureMobver.Application.Gallery;
using System.Text.Json.Serialization;

namespace PictureMobver.Infrastructure.Gallery;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GalleryDownloadAllSettings))]
internal sealed partial class DownloadAllSettingsJsonContext : JsonSerializerContext { }
