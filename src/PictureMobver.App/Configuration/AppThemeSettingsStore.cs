
using PictureMobver.Infrastructure.Serialization;
using System.Text.Json;

namespace PictureMobver.App.Configuration;

/// <summary>Persists presentation preferences independently from provider credentials.</summary>
public sealed class AppThemeSettingsStore
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PictureMobver",
        "app-theme-settings.json");
    private readonly JsonFileStore<AppThemeSettings> _store =
        new(SettingsPath, AppJsonContext.Default.AppThemeSettings);

    public AppThemeSettings Load()
    {
        try
        {
            return Normalize(_store.Load() ?? new AppThemeSettings());
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppThemeSettings();
        }
    }

    public void Save(AppThemeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = Normalize(settings);
        _store.Save(normalized);
    }

    private static AppThemeSettings Normalize(AppThemeSettings settings) => new()
    {
        Theme = settings.Theme.Equals("Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark",
        Accent = settings.Accent.ToLowerInvariant() switch
        {
            "violet" => "Violet",
            "teal" => "Teal",
            _ => "Blue"
        },
        UiScale = double.IsFinite(settings.UiScale) ? Math.Clamp(settings.UiScale, 0.8, 1.2) : 1.0
    };
}
