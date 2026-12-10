using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources.ProvidersBase;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources.Safeboru;

public sealed class SafebooruGalleryProvider : SimpleBooruGalleryProviderBase
{
    private const int MaximumPageSize = 1000;

    public SafebooruGalleryProvider(HttpClient? client = null, string baseUrl = "https://safebooru.org")
        : base("safebooru", "Safebooru", baseUrl, new Uri(baseUrl).Host, client)
    {
    }

    public override async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, MaximumPageSize);
        // Safebooru's DAPI pid is zero-based, unlike the page number exposed by the application.
        var pid = page - 1;
        var url = $"index.php?page=dapi&s=post&q=index&json=1&limit={limit}&pid={pid}&tags={BuildTagQuery(request.Tags ?? string.Empty)}";
        var json = await GetTextAsync(url, cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new GallerySearchPage([], page, false);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("success", out var success) &&
            success.ValueKind == JsonValueKind.False)
        {
            var message = String(root, "message") ?? "Safebooru search API reported failure.";
            throw new InvalidDataException(message);
        }

        if (!TryGetArray(root, out var posts))
            throw new InvalidDataException("Safebooru returned an unexpected DAPI post list response.");

        var rawCount = posts.GetArrayLength();
        var results = posts.EnumerateArray()
            .Select(item => MapBooruPost(item, "id", "tags", "width", "height", "image"))
            .Where(post => post is not null)
            .Cast<GalleryPost>()
            .ToArray();

        return new GallerySearchPage(results, page, rawCount >= limit);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Trim().Length < 2)
            return [];

        var pattern = Uri.EscapeDataString(prefix.Trim() + "%");
        var url = $"index.php?page=dapi&s=tag&q=index&json=1&limit=12&name_pattern={pattern}&orderby=count&order=DESC";
        var json = await GetTextAsync(url, cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return [];
        using var document = JsonDocument.Parse(json);
        if (!TryGetArray(document.RootElement, out var tags))
            return [];

        return tags.EnumerateArray()
            .Select(item => String(item, "name"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray()!;
    }
}
