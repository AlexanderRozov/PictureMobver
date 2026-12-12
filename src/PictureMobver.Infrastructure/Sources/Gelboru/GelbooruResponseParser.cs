using PictureMobver.Core.Models;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PictureMobver.Infrastructure.Sources.Gelboru;

/// <summary>Pure Gelbooru DAPI JSON/XML and public HTML response parsing.</summary>
internal static class GelbooruResponseParser
{
    private const int HtmlPageSize = 42;
    private const RegexOptions HtmlOptions = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    internal delegate GalleryPost? PostFactory(
        long? id, string? fileUrl, string? previewUrl, IReadOnlyList<string> tags,
        int? width, int? height, long? size, string? rating, string? extension);

    public static GallerySearchPage ParseHtmlSearch(
        string html, int page, int offset, Func<string?, Uri?> resolveMedia, PostFactory createPost)
    {
        if (html.Contains("Just a moment", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("cf-chl-", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("Access denied", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Gelbooru returned an access challenge instead of search results. Try again later or use an authenticated API key.");

        var results = new List<GalleryPost>();
        const string postPattern = "<a[^>]*(?<![\\w-])id\\s*=\\s*[\"']?p(?<id>\\d+)[\"']?[^>]*>(?<inner>.*?)</a>";
        foreach (Match match in Regex.Matches(html, postPattern, HtmlOptions))
        {
            if (!long.TryParse(match.Groups["id"].Value, out var id)) continue;
            var imageTag = Regex.Match(match.Groups["inner"].Value, "<img\\b(?<attributes>[^>]*)>", HtmlOptions);
            if (!imageTag.Success) continue;
            var attributes = imageTag.Groups["attributes"].Value;
            var imageUrl = Regex.Match(attributes,
                "(?<![\\w-])src\\s*=\\s*[\"'](?<url>[^\"']+)[\"']",
                RegexOptions.IgnoreCase);
            if (!imageUrl.Success)
                imageUrl = Regex.Match(attributes,
                    "(?<![\\w-])(?:data-src|data-original|data-lazy-src|srcset)\\s*=\\s*[\"'](?<url>[^\"']+)[\"']",
                    RegexOptions.IgnoreCase);
            if (!imageUrl.Success) continue;

            var previewValue = WebUtility.HtmlDecode(imageUrl.Groups["url"].Value).Trim();
            if (previewValue.Contains(',', StringComparison.Ordinal))
                previewValue = previewValue.Split(',', StringSplitOptions.TrimEntries)[0].Split(' ')[0];
            var preview = resolveMedia(previewValue)?.AbsoluteUri;
            if (preview is null) continue;

            var tagsMatch = Regex.Match(match.Groups["inner"].Value,
                "(?<![\\w-])title\\s*=\\s*[\"'](?<tags>[^\"']*)[\"']", RegexOptions.IgnoreCase);
            var tags = SplitTags(WebUtility.HtmlDecode(tagsMatch.Groups["tags"].Value));
            var fileUrl = preview.Replace("/thumbnails/", "/images/", StringComparison.OrdinalIgnoreCase)
                .Replace("/thumbnail_", "/", StringComparison.OrdinalIgnoreCase);
            var post = createPost(id, fileUrl, preview, tags, null, null, null, null, Path.GetExtension(fileUrl));
            if (post is not null) results.Add(post);
        }

        var offsets = Regex.Matches(html, @"[?&]pid=(?<offset>\d+)", RegexOptions.IgnoreCase)
            .Select(match => long.TryParse(match.Groups["offset"].Value, out var value) ? (long?)value : null)
            .Where(value => value.HasValue).Select(value => value!.Value).Distinct().ToArray();
        long? estimatedCount = offsets.Length > 0 ? offsets.Max() + HtmlPageSize : null;
        var estimatedPages = estimatedCount.HasValue
            ? Math.Max(1, (int)Math.Ceiling(estimatedCount.Value / (double)HtmlPageSize))
            : (int?)null;
        var hasNextPage = results.Count >= HtmlPageSize ||
            offsets.Any(value => value > offset) ||
            (estimatedPages.HasValue && page < estimatedPages.Value);
        return new GallerySearchPage(results, page, hasNextPage,
            estimatedCount, IsTotalCountExact: false, TotalPages: estimatedPages);
    }

    public static GallerySearchPage ParseJsonPosts(
        JsonElement root, int page, int requestedLimit,
        Func<string?, Uri?> resolveMedia, PostFactory createPost)
    {
        if (root.ValueKind == JsonValueKind.String)
            throw new InvalidDataException($"Gelbooru API error: {root.GetString()}");

        JsonElement posts = default;
        if (root.ValueKind == JsonValueKind.Array) posts = root;
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("error", out var error))
                throw new InvalidDataException($"Gelbooru API error: {error}");
            if (root.TryGetProperty("post", out var value)) posts = value;
        }

        var results = new List<GalleryPost>();
        if (posts.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in posts.EnumerateArray())
            {
                var post = MapJsonPost(item, resolveMedia, createPost);
                if (post is not null) results.Add(post);
            }
        }
        else if (posts.ValueKind == JsonValueKind.Object)
        {
            var post = MapJsonPost(posts, resolveMedia, createPost);
            if (post is not null) results.Add(post);
        }
        else if (posts.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            throw new InvalidDataException("Gelbooru returned an unsupported DAPI post shape.");

        long? totalCount = null;
        if (root.ValueKind == JsonValueKind.Object &&
            (root.TryGetProperty("@attributes", out var attributes) || root.TryGetProperty("attributes", out attributes)) &&
            attributes.ValueKind == JsonValueKind.Object)
            totalCount = Number(attributes, "count");

        var limit = Math.Clamp(requestedLimit, 1, 100);
        var totalPages = totalCount.HasValue
            ? Math.Max(1, (int)Math.Ceiling(totalCount.Value / (double)limit))
            : (int?)null;
        return new GallerySearchPage(results, page, results.Count >= limit,
            totalCount, totalCount.HasValue, totalPages);
    }

    public static GallerySearchPage ParseXmlPosts(
        string xml, int page, int requestedLimit,
        Func<string?, Uri?> resolveMedia, PostFactory createPost)
    {
        var document = XDocument.Parse(xml);
        var root = document.Root;
        if (root is null) return new GallerySearchPage([], page, false);
        var error = root.Element("error")?.Value ?? root.Element("response")?.Attribute("reason")?.Value;
        if (!string.IsNullOrWhiteSpace(error)) throw new InvalidDataException($"Gelbooru API error: {error}");

        IEnumerable<XElement> elements = root.Name.LocalName == "post"
            ? [root]
            : root.Descendants().Where(x => x.Name.LocalName == "post");
        var results = new List<GalleryPost>();
        foreach (var item in elements)
        {
            string? Attr(string name) => item.Attribute(name)?.Value;
            var preview = Attr("preview_url") ?? Attr("sample_url");
            var sampleUrl = resolveMedia(Attr("sample_url"))?.AbsoluteUri;
            var fileUrl = Attr("file_url");
            if (string.IsNullOrWhiteSpace(fileUrl) && !string.IsNullOrWhiteSpace(preview))
                fileUrl = preview.Replace("/thumbnails/", "/images/", StringComparison.OrdinalIgnoreCase)
                    .Replace("thumbnail_", string.Empty, StringComparison.OrdinalIgnoreCase);
            var imageName = Attr("image");
            var post = createPost(
                long.TryParse(Attr("id"), out var id) ? id : null,
                fileUrl, preview, SplitTags(Attr("tags")),
                int.TryParse(Attr("width"), out var width) ? width : null,
                int.TryParse(Attr("height"), out var height) ? height : null,
                long.TryParse(Attr("file_size"), out var size) ? size : null,
                Attr("rating"),
                imageName is null ? Path.GetExtension(fileUrl) : Path.GetExtension(imageName));
            if (post is not null) results.Add(post with { SampleUrl = sampleUrl });
        }

        var totalCount = long.TryParse(root.Attribute("count")?.Value, out var count) ? count : (long?)null;
        var limit = Math.Clamp(requestedLimit, 1, 100);
        var totalPages = totalCount.HasValue
            ? Math.Max(1, (int)Math.Ceiling(totalCount.Value / (double)limit))
            : (int?)null;
        return new GallerySearchPage(results, page, results.Count >= limit,
            totalCount, totalCount.HasValue, totalPages);
    }

    public static IReadOnlyList<Uri> ExtractOriginalMediaUrls(Uri baseUri, GalleryPost post, string detailHtml)
    {
        var candidates = new List<Uri>();
        var imageElement = Regex.Match(detailHtml,
            """<(?:a|img)\b(?=[^>]*(?<![\w-])id=["']image["'])[^>]*>""", RegexOptions.IgnoreCase);
        if (!imageElement.Success) return candidates;

        var imageElements = new List<string> { imageElement.Value };
        if (imageElement.Value.StartsWith("<a", StringComparison.OrdinalIgnoreCase))
        {
            var imageContainer = Regex.Match(detailHtml,
                """<a\b(?=[^>]*(?<![\w-])id=["']image["'])[^>]*>.*?</a>""", HtmlOptions);
            if (imageContainer.Success)
            {
                var nestedImage = Regex.Match(imageContainer.Value, """<img\b[^>]*>""", RegexOptions.IgnoreCase);
                if (nestedImage.Success) imageElements.Add(nestedImage.Value);
            }
        }

        foreach (var element in imageElements)
            foreach (var attribute in new[] { "href", "src", "data-src", "data-original" })
            {
                var value = Regex.Match(element, $@"(?<![\w-]){attribute}\s*=\s*[""'](?<url>[^""']+)[""']", RegexOptions.IgnoreCase);
                if (!value.Success) continue;
                var raw = WebUtility.HtmlDecode(value.Groups["url"].Value);
                if (!Uri.TryCreate(baseUri, raw, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps ||
                    string.Equals(uri.AbsoluteUri, post.FileUrl, StringComparison.OrdinalIgnoreCase) ||
                    candidates.Any(x => string.Equals(x.AbsoluteUri, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                    continue;
                candidates.Add(uri);
            }
        return candidates;
    }

    private static GalleryPost? MapJsonPost(
        JsonElement item, Func<string?, Uri?> resolveMedia, PostFactory createPost)
    {
        var preview = String(item, "preview_url") ?? String(item, "sample_url");
        var sampleUrl = resolveMedia(String(item, "sample_url"))?.AbsoluteUri;
        var fileUrl = String(item, "file_url");
        if (string.IsNullOrWhiteSpace(fileUrl) && !string.IsNullOrWhiteSpace(preview))
            fileUrl = preview.Replace("/thumbnails/", "/images/", StringComparison.OrdinalIgnoreCase)
                .Replace("thumbnail_", string.Empty, StringComparison.OrdinalIgnoreCase);
        var imageName = String(item, "image");
        var post = createPost(Number(item, "id"), fileUrl, preview, SplitTags(String(item, "tags")),
            (int?)Number(item, "width"), (int?)Number(item, "height"), Number(item, "file_size"),
            String(item, "rating"), imageName is null ? Path.GetExtension(fileUrl) : Path.GetExtension(imageName));
        return post is null ? null : post with { SampleUrl = sampleUrl };
    }

    private static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static long? Number(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number)) return number;
        return null;
    }

    private static IReadOnlyList<string> SplitTags(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] :
            value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
