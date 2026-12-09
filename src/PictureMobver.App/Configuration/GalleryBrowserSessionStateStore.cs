using System.Text.Json;
using System.Text.Json.Serialization;

namespace PictureMobver.App.Configuration;

public sealed class GalleryBrowserSessionState
{
    public List<string> SelectedSources { get; set; } = [];
    public List<string> IncludedTags { get; set; } = [];
    public List<string> ExcludedTags { get; set; } = [];
    public string AdvancedQuery { get; set; } = string.Empty;
    public int Page { get; set; } = 1;
    public int ThumbnailNextIndex { get; set; }
    public double ScrollOffset { get; set; }
    public bool AllowLargeResultThumbnails { get; set; }
    public bool BackgroundThumbnailLoading { get; set; } = true;
    public int ThumbnailConcurrency { get; set; } = 4;
    public bool IsPaused { get; set; }
    public int LoadedThumbnailCount { get; set; }
    public int ThumbnailErrorCount { get; set; }
}

/// <summary>Persists gallery search and thumbnail pipeline state between application sessions.</summary>
public sealed class GalleryBrowserSessionStateStore
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PictureMobver",
        "gallery-browser-state.json");

    public GalleryBrowserSessionState Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return new GalleryBrowserSessionState();

            return JsonSerializer.Deserialize(
                       File.ReadAllText(SettingsPath),
                       GalleryBrowserSessionStateJsonContext.Default.GalleryBrowserSessionState)
                   ?? new GalleryBrowserSessionState();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new GalleryBrowserSessionState();
        }
    }

    public void Save(GalleryBrowserSessionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(
            state, GalleryBrowserSessionStateJsonContext.Default.GalleryBrowserSessionState));
        File.Move(temporaryPath, SettingsPath, overwrite: true);
    }
}


[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GalleryBrowserSessionState))]
internal partial class GalleryBrowserSessionStateJsonContext : JsonSerializerContext
{
}
