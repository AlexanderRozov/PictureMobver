using System.Text.Json.Serialization;
using PictureMobver.Core.Models;

namespace PictureMobver.App;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GalleryDownloadAllSettings))]
internal sealed partial class GalleryDownloadAllJsonContext : JsonSerializerContext { }
