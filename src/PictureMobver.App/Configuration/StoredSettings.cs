using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PictureMobver.App.Configuration;

internal sealed class StoredSettings { public string? ProtectedPixivSession { get; set; } public string ZerochanUserName { get; set; } = "PictureMobver"; }
