using System.Text.Json;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources.Danboru;

/// <summary>Pure mapping of Danbooru API JSON posts to provider-neutral gallery models.</summary>
internal static class DanbooruJsonParser
{
    public static GalleryPost? ParsePost(JsonElement element, Uri baseUri)
    {
        var id = GetInt64(element, "id");
        if (id is null) return null;

        var originalValue = GetString(element, "file_url");
        var previewValue = GetString(element, "preview_file_url") ??
                           GetString(element, "large_file_url") ?? originalValue;
        var originalUrl = string.IsNullOrWhiteSpace(originalValue) ? null : ResolveMediaUrl(baseUri, originalValue);
        var previewUrl = string.IsNullOrWhiteSpace(previewValue) ? null : ResolveMediaUrl(baseUri, previewValue);
        var mediaUrl = originalUrl ?? previewUrl;
        var tags = GetString(element, "tag_string")?
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        var extensionSource = mediaUrl?.AbsolutePath ?? string.Empty;
        var extension = Path.GetExtension(extensionSource);
        if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";

        return new GalleryPost(
            "danbooru", id.Value,
            previewUrl?.AbsoluteUri ?? mediaUrl?.AbsoluteUri ?? string.Empty,
            mediaUrl?.AbsoluteUri ?? string.Empty,
            tags,
            GetInt32(element, "image_width"),
            GetInt32(element, "image_height"),
            GetInt64(element, "file_size"),
            GetString(element, "rating"),
            NormalizeExtension(extension))
        {
            IsSample = originalUrl is null && previewUrl is not null,
            SampleUrl = originalUrl is null ? null : previewUrl?.AbsoluteUri
        };
    }

    private static Uri? ResolveMediaUrl(Uri baseUri, string value)
    {
        if (!Uri.TryCreate(baseUri, value, out var uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps ? uri : null;
    }

    private static string NormalizeExtension(string? extension)
    {
        var normalized = (extension ?? ".jpg").ToLowerInvariant();
        return normalized is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".avif"
            ? normalized : ".jpg";
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? GetInt64(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.TryGetInt64(out var number) ? number : null;

    private static int? GetInt32(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.TryGetInt32(out var number) ? number : null;
}
