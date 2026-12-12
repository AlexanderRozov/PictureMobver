using PictureMobver.Infrastructure.Serialization;
using PictureMobver.Application.Gallery;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Gallery;

/// <summary>
/// Persists browser session state at the same AppData path and JSON property shape as the
/// former desktop-owned store.
/// </summary>
public sealed class JsonGalleryBrowserSessionStore : IGalleryBrowserSessionStore
{
    private readonly string _path;

    public JsonGalleryBrowserSessionStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver",
            "gallery-browser-state.json");
    }

    public GalleryBrowserSessionState Load()
    {
        try
        {
            if (!File.Exists(_path))
                return new GalleryBrowserSessionState();

            return JsonSerializer.Deserialize(
                       File.ReadAllText(_path),
                       InfrastructureJsonContext.Indented.GalleryBrowserSessionState)
                   ?? new GalleryBrowserSessionState();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new GalleryBrowserSessionState();
        }
    }

    public void Save(GalleryBrowserSessionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = _path + ".tmp";
        File.WriteAllText(
            temporaryPath,
            JsonSerializer.Serialize(state, InfrastructureJsonContext.Indented.GalleryBrowserSessionState));
        File.Move(temporaryPath, _path, overwrite: true);
    }
}
