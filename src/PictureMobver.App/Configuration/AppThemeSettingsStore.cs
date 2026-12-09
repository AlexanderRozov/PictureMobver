using System.Text.Json;
using System.Text.Json.Serialization;

namespace PictureMobver.App.Configuration;

/// <summary>Persists presentation preferences independently from provider credentials.</summary>
public sealed class AppThemeSettingsStore
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PictureMobver",
        "app-theme-settings.json");

    public AppThemeSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return new AppThemeSettings();

            using var stream = File.OpenRead(SettingsPath);
            var value = JsonSerializer.Deserialize(
                stream,
                AppThemeSettingsJsonContext.Default.AppThemeSettings);
            return Normalize(value ?? new AppThemeSettings());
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
        var directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = SettingsPath + ".tmp";
        using (var stream = File.Create(temporaryPath))
        {
            JsonSerializer.Serialize(
                stream,
                normalized,
                AppThemeSettingsJsonContext.Default.AppThemeSettings);
        }
        File.Move(temporaryPath, SettingsPath, overwrite: true);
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

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppThemeSettings))]
internal partial class AppThemeSettingsJsonContext : JsonSerializerContext
{
}
