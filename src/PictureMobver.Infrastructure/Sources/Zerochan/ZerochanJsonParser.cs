using System.Text.Json;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources.Zerochan;

/// <summary>Pure Zerochan JSON response-to-post mapping.</summary>
internal static class ZerochanJsonParser
{
    public static IEnumerable<JsonElement> FindItems(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return root.EnumerateArray().ToArray();
        foreach (var name in new[] { "items", "data", "images" })
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array)
                return value.EnumerateArray().ToArray();
        throw new InvalidDataException("Zerochan returned an unrecognized JSON response: image list is missing.");
    }

    public static bool TryMapPost(JsonElement item, out GalleryPost post)
    {
        post = null!;
        var id = ReadLong(item, "id");
        var file = ReadString(item, "full") ?? ReadString(item, "url");
        var preview = ReadString(item, "url") ?? file;
        if (id is null || string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(preview))
            return false;

        var tags = new List<string>();
        if (item.TryGetProperty("tags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array)
            foreach (var tag in tagArray.EnumerateArray())
            {
                var value = tag.ValueKind == JsonValueKind.String ? tag.GetString() : ReadString(tag, "name");
                if (!string.IsNullOrWhiteSpace(value)) tags.Add(value);
            }

        var extension = Path.GetExtension(new Uri(file).AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";
        post = new GalleryPost("zerochan", id.Value, preview, file, tags,
            ReadInt(item, "width"), ReadInt(item, "height"), ReadLong(item, "size"),
            ReadString(item, "rating"), extension);
        return true;
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static long? ReadLong(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number)
            ? number : null;

    private static int? ReadInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number)
            ? number : null;
}
