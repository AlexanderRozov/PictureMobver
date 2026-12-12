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
    private readonly JsonFileStore<GalleryBrowserSessionState> _store;

    public JsonGalleryBrowserSessionStore(string? path = null)
    {
        var filePath = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PictureMobver",
            "gallery-browser-state.json");
        _store = new JsonFileStore<GalleryBrowserSessionState>(
            filePath, InfrastructureJsonContext.Indented.GalleryBrowserSessionState);
    }

    public GalleryBrowserSessionState Load()
    {
        try
        {
            return _store.Load() ?? new GalleryBrowserSessionState();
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
        _store.Save(state);
    }
}
