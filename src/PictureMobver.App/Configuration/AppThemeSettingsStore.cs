using System.Text.Json;
using System.Text.Json.Serialization;

namespace PictureMobver.App.Configuration;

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
            return JsonSerializer.Deserialize(
                stream,
                AppThemeSettingsJsonContext.Default.AppThemeSettings) ?? new AppThemeSettings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppThemeSettings();
        }
    }

    public void Save(AppThemeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = new AppThemeSettings
        {
            Theme = settings.Theme.Equals("Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark",
            Accent = settings.Accent.ToLowerInvariant() switch
            {
                "violet" => "Violet",
                "teal" => "Teal",
                _ => "Blue"
            }
        };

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
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppThemeSettings))]
internal partial class AppThemeSettingsJsonContext : JsonSerializerContext
{
}
