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
    private readonly JsonFileStore<GalleryDownloadAllSettings> _store;

    public JsonDownloadAllSettingsStore(string? path = null)
    {
        var filePath = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver",
            "gallery-download-all.json");
        _store = new JsonFileStore<GalleryDownloadAllSettings>(
            filePath, InfrastructureJsonContext.Indented.GalleryDownloadAllSettings);
    }

    public GalleryDownloadAllSettings Load()
    {
        try
        {
            return _store.Load() ?? new GalleryDownloadAllSettings();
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
            _store.Save(settings);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Settings persistence is best-effort, matching the previous desktop behavior.
        }
    }
}
