namespace PictureMobver.App.Configuration;

public sealed class StoredSettings
{
    public string? ProtectedPixivSession { get; set; }
    public string? ProtectedPinterestAccessToken { get; set; }
    public string ZerochanUserName { get; set; } = "PictureMobver";
}
