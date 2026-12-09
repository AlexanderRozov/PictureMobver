using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources.ProvidersBase;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources.Konchan;

public sealed class KonachanGalleryProvider : SimpleBooruGalleryProviderBase
{
    private const int MaximumPageSize = 100;

    public KonachanGalleryProvider(HttpClient? client = null, string baseUrl = "https://konachan.com")
        : base("konachan", "Konachan", baseUrl, new Uri(baseUrl).Host, client)
    {
    }

    public override async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, MaximumPageSize);
        var url = $"post.json?limit={limit}&page={page}&tags={BuildTagQuery(request.Tags ?? string.Empty)}";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (!TryGetArray(document.RootElement, out var posts))
            throw new InvalidDataException("Konachan returned an unexpected post list response.");

        var rawCount = posts.GetArrayLength();
        var results = posts.EnumerateArray()
            .Select(item => MapBooruPost(item, "id", "tags", "width", "height", "file_ext"))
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

        var url = $"tag.json?limit=12&name={Uri.EscapeDataString(prefix.Trim())}";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        return document.RootElement.EnumerateArray()
            .Select(item => String(item, "name"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray()!;
    }
}

/// <summary>Safebooru read-only Gelbooru 0.2 DAPI adapter.</summary>
