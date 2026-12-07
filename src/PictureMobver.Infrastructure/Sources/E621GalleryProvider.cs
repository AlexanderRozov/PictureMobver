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

/// <summary>e621 API provider. e621 requires a descriptive User-Agent and has stricter request limits.</summary>
public sealed class E621GalleryProvider(HttpClient? client = null)
    : BooruGalleryProviderBase("e621", "e621", "https://e621.net", client)
{
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresAt, long Count)> _postCountCache = new(StringComparer.Ordinal);
    private long _lastRequestTimestamp;

    private async Task WaitForRequestSlotAsync(CancellationToken cancellationToken)
    {
        await _requestGate.WaitAsync(cancellationToken);
        try
        {
            var elapsed = _lastRequestTimestamp == 0
                ? TimeSpan.FromSeconds(1)
                : System.Diagnostics.Stopwatch.GetElapsedTime(_lastRequestTimestamp);
            var delay = TimeSpan.FromMilliseconds(550) - elapsed;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
            _lastRequestTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        finally { _requestGate.Release(); }
    }

    public override async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 320);
        var url = $"posts.json?limit={limit}&page={page}&tags={Uri.EscapeDataString(request.Tags ?? string.Empty)}";
        await WaitForRequestSlotAsync(cancellationToken);
        using var json = await GetJsonAsync(url, cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("posts", out var posts) || posts.ValueKind != JsonValueKind.Array)
            return new GallerySearchPage([], page, false);

        var results = new List<GalleryPost>();
        foreach (var item in posts.EnumerateArray())
        {
            if (!item.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.Object) continue;
            var tags = new List<string>();
            if (item.TryGetProperty("tags", out var tagGroups) && tagGroups.ValueKind == JsonValueKind.Object)
                foreach (var group in tagGroups.EnumerateObject())
                    if (group.Value.ValueKind == JsonValueKind.Array)
                        tags.AddRange(group.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));

            var previewUrl = item.TryGetProperty("preview", out var preview) && preview.ValueKind == JsonValueKind.Object
                ? String(preview, "url") : null;
            var sampleUrl = item.TryGetProperty("sample", out var sample) && sample.ValueKind == JsonValueKind.Object
                ? String(sample, "url") : null;
            var post = CreatePost(Number(item, "id"), String(file, "url"),
                previewUrl ?? sampleUrl,
                tags,
                (int?)Number(file, "width"), (int?)Number(file, "height"),
                Number(file, "size"), String(item, "rating"), String(file, "ext"));
            if (post is not null) results.Add(post);
        }
        long? totalCount = null;
        var countKey = request.Tags ?? string.Empty;
        if (_postCountCache.TryGetValue(countKey, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            totalCount = cached.Count;
        }
        else
        {
            try
            {
                await WaitForRequestSlotAsync(cancellationToken);
                using var countJson = await GetJsonAsync($"posts/count.json?tags={Uri.EscapeDataString(countKey)}", cancellationToken);
                totalCount = ReadPostCount(countJson.RootElement);
                if (totalCount.HasValue)
                    _postCountCache[countKey] = (DateTimeOffset.UtcNow.AddMinutes(2), totalCount.Value);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException)
            {
                // Keep search results usable when the optional count endpoint is unavailable.
            }
        }

        var totalPages = totalCount.HasValue
            ? Math.Max(1, (int)Math.Ceiling(totalCount.Value / (double)limit))
            : (int?)null;
        return new GallerySearchPage(results, page, results.Count == limit, totalCount,
            IsTotalCountExact: totalCount.HasValue, TotalPages: totalPages);
    }

    private static long? ReadPostCount(JsonElement root)
    {
        if (TryReadCountValue(root, out var direct))
            return direct;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("counts", out var counts) && counts.ValueKind == JsonValueKind.Object &&
            counts.TryGetProperty("posts", out var nested) && TryReadCountValue(nested, out var nestedValue))
            return nestedValue;
        if (root.TryGetProperty("count", out var count) && TryReadCountValue(count, out var value))
            return value;
        if (root.TryGetProperty("posts", out var postCount) && TryReadCountValue(postCount, out var postsValue))
            return postsValue;
        return null;
    }

    private static bool TryReadCountValue(JsonElement element, out long count)
    {
        count = 0;
        return element.ValueKind == JsonValueKind.Number &&
               element.TryGetInt64(out count) &&
               count >= 0;
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2) return [];
        var url = $"tags.json?limit=12&search[name_matches]={Uri.EscapeDataString(prefix + "*")}&search[order]=count";
        await WaitForRequestSlotAsync(cancellationToken);
        using var json = await GetJsonAsync(url, cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Array) return [];
        return json.RootElement.EnumerateArray().Select(x => String(x, "name"))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray()!;
    }
}
