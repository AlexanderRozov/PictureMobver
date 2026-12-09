using System.Text.Json;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources.WallHeaven;

/// <summary>Pure mapping of Wallhaven API JSON objects to gallery posts.</summary>
internal static class WallhavenJsonParser
{
    public static bool TryParsePost(JsonElement item, out GalleryPost post)
    {
        post = default!;
        var externalId = ReadString(item, "id");
        var fileUrl = ReadString(item, "path");
        var thumbs = item.TryGetProperty("thumbs", out var thumbObject) &&
                     thumbObject.ValueKind == JsonValueKind.Object ? thumbObject : default;
        var previewUrl = ReadString(thumbs, "small") ?? ReadString(thumbs, "large");
        if (string.IsNullOrWhiteSpace(externalId) ||
            !TryParseExternalId(externalId, out var numericId) ||
            !IsHttpsUrl(fileUrl, "w.wallhaven.cc") ||
            !IsHttpsUrl(previewUrl, "th.wallhaven.cc"))
            return false;

        var mime = ReadString(item, "file_type");
        var extension = mime?.ToLowerInvariant() switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/avif" => ".avif",
            _ => Path.GetExtension(new Uri(fileUrl!, UriKind.Absolute).AbsolutePath)
        };
        if (string.IsNullOrWhiteSpace(extension)) extension = ".img";

        var tags = new List<string>();
        if (item.TryGetProperty("tags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array)
            foreach (var tag in tagArray.EnumerateArray())
            {
                var name = ReadString(tag, "name");
                if (!string.IsNullOrWhiteSpace(name)) tags.Add(name);
            }

        post = new GalleryPost("wallhaven", numericId, previewUrl!, fileUrl!, tags,
            ReadInt(item, "dimension_x"), ReadInt(item, "dimension_y"),
            ReadLong(item, "file_size"), ReadString(item, "purity"), extension);
        return true;
    }

    private static bool TryParseExternalId(string value, out long id)
    {
        id = 0;
        if (value.Length is < 1 or > 12) return false;
        try
        {
            foreach (var character in value.ToLowerInvariant())
            {
                var digit = character is >= '0' and <= '9'
                    ? character - '0'
                    : character is >= 'a' and <= 'z' ? character - 'a' + 10 : -1;
                if (digit < 0) return false;
                id = checked(id * 36 + digit);
            }
            return true;
        }
        catch (OverflowException)
        {
            id = 0;
            return false;
        }
    }

    private static bool IsHttpsUrl(string? value, string expectedHost) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.Equals(expectedHost, StringComparison.OrdinalIgnoreCase);

    internal static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static int? ReadInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.TryGetInt32(out var result) ? result : null;

    internal static long? ReadLong(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.TryGetInt64(out var result) ? result : null;
}
