using System.Text.Json;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources.Pixiv;

/// <summary>Pure mapping of Pixiv illustration search JSON objects to gallery posts.</summary>
internal static class PixivJsonParser
{
    public static bool TryMapPost(JsonElement item, out GalleryPost post)
    {
        post = null!;
        var id = ReadLong(item, "id");
        var preview = ReadString(item, "url");
        if (id is null || string.IsNullOrWhiteSpace(preview)) return false;

        var tags = new List<string>();
        if (item.TryGetProperty("tags", out var tagObject) &&
            tagObject.ValueKind == JsonValueKind.Object &&
            tagObject.TryGetProperty("tags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array)
            foreach (var tag in tagArray.EnumerateArray())
                if (ReadString(tag, "tag") is { Length: > 0 } value) tags.Add(value);

        var file = ConvertToOriginalCandidate(preview, id.Value);
        var extension = Path.GetExtension(new Uri(file).AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";
        post = new GalleryPost("pixiv", id.Value, preview, file, tags,
            ReadInt(item, "width"), ReadInt(item, "height"), ReadLong(item, "fileSize"),
            ReadString(item, "illustType"), extension);
        return true;
    }

    public static string ConvertToOriginalCandidate(string preview, long id)
    {
        var uri = new Uri(preview, UriKind.Absolute);
        var path = uri.AbsolutePath
            .Replace("/c/250x250_80_a2/img-master/", "/img-original/", StringComparison.OrdinalIgnoreCase)
            .Replace("/c/540x540_70/img-master/", "/img-original/", StringComparison.OrdinalIgnoreCase)
            .Replace("/img-master/", "/img-original/", StringComparison.OrdinalIgnoreCase)
            .Replace("_master1200", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("_square1200", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("_custom1200", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (!path.Contains("/img-original/", StringComparison.OrdinalIgnoreCase))
            path = $"/img-original/{id}_p0.jpg";
        return new UriBuilder(uri) { Path = path }.Uri.AbsoluteUri;
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? ReadLong(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        return value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out number) ? number : null;
    }

    private static int? ReadInt(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out number) ? number : null;
    }
}
