using PictureMobver.Infrastructure.Serialization;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>
/// Source-generated JSON persistence for Download All settings. The default path and JSON
/// property shape intentionally match the previous App-owned store for backward compatibility.
/// </summary>
public sealed class JsonDownloadAllSettingsStore : IDownloadAllSettingsStore
{
    private readonly string _path;

    public JsonDownloadAllSettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver",
            "gallery-download-all.json");
    }

    public GalleryDownloadAllSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
                return new GalleryDownloadAllSettings();

            using var stream = File.OpenRead(_path);
            return JsonSerializer.Deserialize(
                stream,
                InfrastructureJsonContext.Indented.GalleryDownloadAllSettings)
                ?? new GalleryDownloadAllSettings();
        }
        catch (Exception exception) when (
            exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return new GalleryDownloadAllSettings();
        }
    }

    public void Save(GalleryDownloadAllSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var temporaryPath = _path + ".tmp";
            using (var stream = File.Create(temporaryPath))
            {
                JsonSerializer.Serialize(
                    stream,
                    settings,
                    InfrastructureJsonContext.Indented.GalleryDownloadAllSettings);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Settings persistence is best-effort, matching the previous desktop behavior.
        }
    }
}
