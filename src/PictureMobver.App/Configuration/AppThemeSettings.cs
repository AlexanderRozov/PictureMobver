namespace PictureMobver.App.Configuration;

public sealed record AppThemeSettings
{
    public string Theme { get; init; } = "Dark";
    public string Accent { get; init; } = "Blue";
    public double UiScale { get; init; } = 1.0;
}
