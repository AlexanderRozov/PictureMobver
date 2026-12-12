using PictureMobver.Core.Models;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources.ProvidersBase;

/// <summary>
/// Shared Moebooru JSON API support for yande.re and Konachan: one-based <c>post.json</c> paging,
/// tag autocomplete and mapping hooks for the few response differences between the sites.
/// </summary>
public abstract class MoebooruGalleryProviderBase : SimpleBooruGalleryProviderBase
{
    private const int MaximumPageSize = 100;
    private const int SuggestionLimit = 12;

    protected MoebooruGalleryProviderBase(
        string sourceId, string displayName, string baseUrl, HttpClient? client)
        : base(sourceId, displayName, baseUrl, new Uri(baseUrl).Host, client)
    {
    }

    /// <summary>Tag text placed into the <c>tags=</c> query parameter.</summary>
    protected virtual string EscapeTagQuery(string tags) => Uri.EscapeDataString(tags.Trim());

    /// <summary>Whether a non-array JSON body is an empty page instead of a protocol error.</summary>
    protected virtual bool AllowEmptyResponse => false;

    /// <summary>Whether another page exists for the received response.</summary>
    protected virtual bool HasMore(int rawCount, int mappedCount, int limit) => rawCount >= limit;

    /// <summary>Autocomplete query; <c>null</c> skips the request for too-short prefixes.</summary>
    protected virtual string? BuildSuggestionQuery(string prefix)
    {
        var trimmed = prefix.Trim();
        return trimmed.Length < 2 ? null : trimmed;
    }

    protected virtual GalleryPost? MapPost(JsonElement item) =>
        MapBooruPost(item, "id", "tags", "width", "height", "file_ext");

    /// <summary>Locates the post array in a response body.</summary>
    protected virtual bool TryReadPostArray(JsonElement root, out JsonElement posts) =>
        TryGetArray(root, out posts);

    public override async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, MaximumPageSize);
        var url = $"post.json?limit={limit}&page={page}&tags={EscapeTagQuery(request.Tags ?? string.Empty)}";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (!TryReadPostArray(document.RootElement, out var posts))
        {
            if (AllowEmptyResponse)
                return new GallerySearchPage([], page, false);
            throw new InvalidDataException(
                $"{DisplayName} returned an unexpected post list response.");
        }

        var rawCount = posts.GetArrayLength();
        var results = posts.EnumerateArray()
            .Select(MapPost)
            .Where(post => post is not null)
            .Cast<GalleryPost>()
            .ToArray();

        return new GallerySearchPage(results, page, HasMore(rawCount, results.Length, limit));
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        var query = BuildSuggestionQuery(prefix);
        if (query is null)
            return [];

        var url = $"tag.json?limit={SuggestionLimit}&name={Uri.EscapeDataString(query)}";
        using var document = await GetJsonAsync(url, cancellationToken);
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? ReadTagNames(document.RootElement)
            : [];
    }
}
