using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>yande.re (Moebooru API) gallery provider.</summary>
public sealed class YandereGalleryProvider(HttpClient? client = null)
    : BooruGalleryProviderBase("yandere", "yande.re", "https://yande.re", client)
{
    public override async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 100);
        var url = $"post.json?limit={limit}&page={page}&tags={Uri.EscapeDataString(request.Tags ?? string.Empty)}";
        using var json = await GetJsonAsync(url, cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Array)
            return new GallerySearchPage([], page, false);

        var results = new List<GalleryPost>();
        foreach (var item in json.RootElement.EnumerateArray())
        {
            var post = CreatePost(Number(item, "id"), String(item, "file_url"),
                String(item, "preview_url") ?? String(item, "sample_url"),
                SplitTags(String(item, "tags")),
                (int?)Number(item, "width"), (int?)Number(item, "height"),
                Number(item, "file_size"), String(item, "rating"), String(item, "file_ext"));
            if (post is not null) results.Add(post);
        }
        return new GallerySearchPage(results, page, results.Count == limit);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2) return [];
        var url = $"tag.json?limit=12&name={Uri.EscapeDataString(prefix + "*")}";
        using var json = await GetJsonAsync(url, cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Array) return [];
        return json.RootElement.EnumerateArray().Select(x => String(x, "name"))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray()!;
    }
}
