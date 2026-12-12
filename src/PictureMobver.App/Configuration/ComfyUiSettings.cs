namespace PictureMobver.App.Configuration;

/// <summary>Persisted connection preferences for the user-managed ComfyUI instance.</summary>
public sealed record ComfyUiSettings
{
    public string BaseUrl { get; init; } = "http://127.0.0.1:8188/";
}
