using System.Globalization;
using System.Text.Json;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources.Pinterest;

/// <summary>Maps official Pinterest API v5 Pin JSON to provider-neutral gallery posts.</summary>
internal static class PinterestJsonParser
{
    public static bool TryMapPin(JsonElement pin, out GalleryPost post)
    {
        post = null!;
        var id = ReadLong(pin, "id");
        if (!id.HasValue || id.Value <= 0)
            return false;

        var media = GetObject(pin, "media");
        var mediaType = ReadString(media, "media_type");
        if (mediaType is not null && !mediaType.Equals("image", StringComparison.OrdinalIgnoreCase))
            return false;

        var images = GetObject(media, "images");
        if (images.ValueKind != JsonValueKind.Object)
            return false;

        var renditions = images.EnumerateObject()
            .Select(property => ReadRendition(property.Value))
            .Where(rendition => rendition is not null)
            .Select(rendition => rendition!.Value)
            .ToArray();
        if (renditions.Length == 0)
            return false;

        var original = renditions
            .OrderByDescending(item => (long)item.Width * item.Height)
            .ThenByDescending(item => item.Width)
            .First();
        var previewCandidates = renditions
            .Where(item => item.Width >= 100 && item.Width <= 500)
            .OrderByDescending(item => item.Width)
            .ToArray();
        var preview = previewCandidates.Length > 0
            ? previewCandidates[0]
            : renditions.OrderBy(item => (long)item.Width * item.Height).First();

        if (!Uri.TryCreate(original.Url, UriKind.Absolute, out var originalUri) ||
            !Uri.TryCreate(preview.Url, UriKind.Absolute, out var previewUri) ||
            !IsPinterestImageHost(originalUri) || !IsPinterestImageHost(previewUri))
            return false;

        var extension = Path.GetExtension(originalUri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 8)
            extension = ".jpg";

        var description = ReadString(pin, "description");
        var title = ReadString(pin, "title");
        var sourceUrl = $"https://www.pinterest.com/pin/{id.Value.ToString(CultureInfo.InvariantCulture)}/";
        post = new GalleryPost(
            "pinterest",
            id.Value,
            previewUri.AbsoluteUri,
            originalUri.AbsoluteUri,
            Array.Empty<string>(),
            original.Width,
            original.Height,
            null,
            null,
            extension.ToLowerInvariant())
        {
            SourcePostUrl = sourceUrl,
            SourceText = string.Join(Environment.NewLine,
                new[] { title, description }.Where(value => !string.IsNullOrWhiteSpace(value)))
        };
        return true;
    }

    private static (string Url, int Width, int Height)? ReadRendition(JsonElement value)
    {
        var url = ReadString(value, "url");
        var width = ReadInt(value, "width");
        var height = ReadInt(value, "height");
        if (string.IsNullOrWhiteSpace(url) || width is not > 0 || height is not > 0)
            return null;
        return (url, width.Value, height.Value);
    }

    private static bool IsPinterestImageHost(Uri uri) =>
        uri.IsAbsoluteUri &&
        uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.Equals("i.pinimg.com", StringComparison.OrdinalIgnoreCase);

    private static JsonElement GetObject(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Object ? value : default;

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? ReadLong(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            return number;
        return value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number)
                ? number : null;
    }

    private static int? ReadInt(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number;
        return null;
    }
}
