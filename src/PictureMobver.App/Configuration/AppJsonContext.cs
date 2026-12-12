using System.Text.Json.Serialization;

namespace PictureMobver.App.Configuration;

/// <summary>Source-generated JSON metadata for App configuration files.</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, WriteIndented = true)]
[JsonSerializable(typeof(AppThemeSettings))]
[JsonSerializable(typeof(StoredSettings))]
[JsonSerializable(typeof(ComfyUiSettings))]
internal partial class AppJsonContext : JsonSerializerContext
{
}
