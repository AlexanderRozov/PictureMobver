namespace PictureMobver.App.Configuration;

public sealed record GalleryProviderSettings(
    string? PixivSessionId = null,
    string ZerochanUserName = "PictureMobver",
    string? PinterestAccessToken = null);
