using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PictureMobver.App.Configuration;

public sealed record GalleryProviderSettings(string? PixivSessionId = null, string ZerochanUserName = "PictureMobver");
