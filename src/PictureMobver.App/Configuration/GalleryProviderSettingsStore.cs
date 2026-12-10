using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PictureMobver.App.Configuration;

/// <summary>Stores provider preferences and protects Pixiv session credentials with Windows DPAPI.</summary>
public sealed class GalleryProviderSettingsStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PictureMobver.ProviderSettings.v1");
    private static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PictureMobver", "gallery-provider-settings.json");
    public GalleryProviderSettings Current { get; private set; } = new();

    public GalleryProviderSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return Current = new GalleryProviderSettings();
            var stored = JsonSerializer.Deserialize(
                File.ReadAllText(SettingsPath),
                GalleryProviderSettingsJsonContext.Default.StoredSettings) ?? new StoredSettings();
            string? session = null;
            if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(stored.ProtectedPixivSession))
            {
                var protectedBytes = Convert.FromBase64String(stored.ProtectedPixivSession);
                var clearBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                try { session = Encoding.UTF8.GetString(clearBytes); }
                finally { CryptographicOperations.ZeroMemory(clearBytes); }
            }
            return Current = new GalleryProviderSettings(session, NormalizeUserName(stored.ZerochanUserName));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or CryptographicException or FormatException)
        {
            return Current = new GalleryProviderSettings();
        }
    }

    public void Save(string? pixivSessionId, string? zerochanUserName)
    {
        var userName = NormalizeUserName(zerochanUserName);
        if (userName.Length > 64 || userName.Any(char.IsControl) || userName.Contains("(") || userName.Contains(")"))
            throw new ArgumentException("Zerochan username must be at most 64 printable characters.", nameof(zerochanUserName));
        string? protectedSession = null;
        if (!string.IsNullOrWhiteSpace(pixivSessionId))
        {
            var session = pixivSessionId.Trim();
            if (session.Length < 8 || session.Length > 256 || session.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == (char)95 || c == (char)45)))
                throw new ArgumentException("Pixiv PHPSESSID contains invalid characters or has an invalid length.", nameof(pixivSessionId));
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Secure Pixiv session storage requires Windows DPAPI.");
            var clearBytes = Encoding.UTF8.GetBytes(session);
            try { protectedSession = Convert.ToBase64String(ProtectedData.Protect(clearBytes, Entropy, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(clearBytes); }
        }
        var stored = new StoredSettings { ProtectedPixivSession = protectedSession, ZerochanUserName = userName };
        var directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(
            stored,
            GalleryProviderSettingsJsonContext.Default.StoredSettings));
        File.Move(temporaryPath, SettingsPath, overwrite: true);
        Current = new GalleryProviderSettings(pixivSessionId, userName);
    }

    private static string NormalizeUserName(string? value) => string.IsNullOrWhiteSpace(value) ? "PictureMobver" : value.Trim();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(StoredSettings))]
internal partial class GalleryProviderSettingsJsonContext : JsonSerializerContext
{
}
