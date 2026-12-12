using PictureMobver.Application.Persistence;
using System.Text.Json;

namespace PictureMobver.App.Configuration;

/// <summary>Loads and validates the ComfyUI endpoint preference.</summary>
public sealed class ComfyUiSettingsStore
{
    internal static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PictureMobver",
        "comfyui-settings.json");

    private readonly IJsonFileStore<ComfyUiSettings> _store;

    public ComfyUiSettingsStore(IJsonFileStore<ComfyUiSettings> store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public ComfyUiSettings Load()
    {
        try
        {
            var settings = _store.Load() ?? new ComfyUiSettings();
            return Normalize(settings);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return new ComfyUiSettings();
        }
    }

    public void Save(ComfyUiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _store.Save(Normalize(settings));
    }

    private static ComfyUiSettings Normalize(ComfyUiSettings settings)
    {
        var value = string.IsNullOrWhiteSpace(settings.BaseUrl)
            ? "http://127.0.0.1:8188/"
            : settings.BaseUrl.Trim();

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException("ComfyUI endpoint must be an absolute HTTP(S) URL without credentials, query or fragment.", nameof(settings));
        }

        return new ComfyUiSettings { BaseUrl = uri.AbsoluteUri.TrimEnd('/') + "/" };
    }
}
