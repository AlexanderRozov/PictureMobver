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

/// <summary>Gelbooru 0.2 DAPI provider with JSON/XML response compatibility.</summary>
public class GelbooruGalleryProvider : BooruGalleryProviderBase
{
    public GelbooruGalleryProvider(HttpClient? client = null)
        : this("gelbooru", "Gelbooru", "https://gelbooru.com", client) { }

    protected GelbooruGalleryProvider(string sourceId, string displayName, string baseUrl, HttpClient? client)
        : base(sourceId, displayName, baseUrl, client)
    {
    }

    protected override void ConfigureRequest(HttpRequestMessage request)
    {
        request.Headers.Referrer = BaseUri;
        request.Headers.TryAddWithoutValidation("Cookie", "fringeBenefits=yup");
    }

    protected virtual string HtmlSearchBaseUrl => BaseUri.AbsoluteUri;
    protected virtual bool AllowHtmlFallbackForAuthentication => true;
    protected virtual string AddApiCredentials(string relativeUrl) => relativeUrl;

    protected string BuildPostSearchUrl(GallerySearchRequest request, bool json)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 100);
        var tags = (request.Tags ?? string.Empty)
            .Replace("order:", "sort:", StringComparison.OrdinalIgnoreCase);
        if (tags.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(x => x.StartsWith("fav:", StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException("Gelbooru DAPI cannot search favorites; use a normal tag query.");
        var url = $"index.php?page=dapi&s=post&q=index&limit={limit}&pid={page - 1}&tags={Uri.EscapeDataString(tags)}";
        return AddApiCredentials(json ? url + "&json=1" : url);
    }

    public override async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var jsonUrl = BuildPostSearchUrl(request, json: true);
        try
        {
            using var json = await GetJsonAsync(jsonUrl, cancellationToken);
            return ParseJsonPosts(json.RootElement, page, request.PageSize);
        }
        catch (JsonException)
        {
            // Some older mirrors still expose the DAPI XML representation. If the response
            // is a challenge page rather than XML, fall back to the public HTML listing.
            try
            {
                return ParseXmlPosts(await GetTextAsync(BuildPostSearchUrl(request, json: false), cancellationToken), page, request.PageSize);
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException)
            {
                return await SearchHtmlAsync(request, page, cancellationToken);
            }
            catch (HttpRequestException ex) when (
                AllowHtmlFallbackForAuthentication &&
                (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                return await SearchHtmlAsync(request, page, cancellationToken);
            }
        }
        catch (InvalidDataException)
        {
            return await SearchHtmlAsync(request, page, cancellationToken);
        }
        catch (HttpRequestException ex) when (
            AllowHtmlFallbackForAuthentication &&
            (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
        {
            // Some Gelbooru deployments allow public HTML search when DAPI authentication is unavailable.
            return await SearchHtmlAsync(request, page, cancellationToken);
        }
        // Do not fan out to XML and HTML endpoints after 429/5xx/network errors:
        // retrying the same search against multiple endpoints amplifies load.

    }

    private async Task<GallerySearchPage> SearchHtmlAsync(GallerySearchRequest request, int page, CancellationToken cancellationToken)
    {
        const int htmlPageSize = 42;
        var tags = (request.Tags ?? string.Empty).Replace("order:", "sort:", StringComparison.OrdinalIgnoreCase);
        var offset = (page - 1) * htmlPageSize;
        var htmlUrl = new Uri(new Uri(HtmlSearchBaseUrl), $"index.php?page=post&s=list&tags={Uri.EscapeDataString(tags)}&pid={offset}").AbsoluteUri;
        var html = System.Net.WebUtility.HtmlDecode(await GetTextAsync(htmlUrl, cancellationToken));
        var results = new List<GalleryPost>();
        // Themes and CDN responses vary: lazy-loaded thumbnails may use data-src,
        // data-original, data-lazy-src or srcset instead of a normal src attribute.
        var pattern = "<a[^>]*id\\s*=\\s*[\"']?p(?<id>\\d+)[\"']?[^>]*>(?<inner>.*?)</a>";
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
            html, pattern, System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (!long.TryParse(match.Groups["id"].Value, out var id)) continue;
            var imageTag = System.Text.RegularExpressions.Regex.Match(match.Groups["inner"].Value,
                "<img\\b(?<attributes>[^>]*)>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
            if (!imageTag.Success) continue;
            var imageUrl = System.Text.RegularExpressions.Regex.Match(imageTag.Groups["attributes"].Value,
                "(?:src|data-src|data-original|data-lazy-src|srcset)\\s*=\\s*[\"'](?<url>[^\"']+)[\"']",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!imageUrl.Success) continue;
            var previewValue = System.Net.WebUtility.HtmlDecode(imageUrl.Groups["url"].Value).Trim();
            if (previewValue.Contains(',', StringComparison.Ordinal))
                previewValue = previewValue.Split(',', StringSplitOptions.TrimEntries)[0].Split(' ')[0];
            var preview = ResolveMedia(previewValue)?.AbsoluteUri;
            if (preview is null) continue;
            var tagsMatch = System.Text.RegularExpressions.Regex.Match(match.Groups["inner"].Value,
                "title\\s*=\\s*[\"'](?<tags>[^\"']*)[\"']",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var tagsForPost = SplitTags(System.Net.WebUtility.HtmlDecode(tagsMatch.Groups["tags"].Value));
            // Same URL normalization as Grabber's Gelbooru 0.2 completeImage().
            var fileUrl = preview.Replace("/thumbnails/", "/images/", StringComparison.OrdinalIgnoreCase)
                .Replace("/thumbnail_", "/", StringComparison.OrdinalIgnoreCase);
            var post = CreatePost(id, fileUrl, preview, tagsForPost, null, null, null, null, Path.GetExtension(fileUrl));
            if (post is not null) results.Add(post);
        }

        // The HTML site has a fixed 42-thumbnail page; keep that page boundary so
        // changing the UI page-size slider cannot create gaps or duplicate offsets.
        // Pagination offsets can provide an upper-bound estimate, not an exact result count.
        // Pagination markup differs between Gelbooru themes and can contain nested wrappers.
        // Read page offsets from the whole HTML document rather than relying on one shallow div match.
        var offsets = System.Text.RegularExpressions.Regex.Matches(
                html, @"[?&]pid=(?<offset>\d+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(match => long.TryParse(match.Groups["offset"].Value, out var value) ? (long?)value : null)
            .Where(value => value.HasValue)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        long? estimatedCount = offsets.Length > 0
            ? offsets.Max() + htmlPageSize
            : null;
        var estimatedPages = estimatedCount.HasValue
            ? Math.Max(1, (int)Math.Ceiling(estimatedCount.Value / (double)htmlPageSize))
            : (int?)null;
        var hasNextPage = results.Count >= htmlPageSize ||
            offsets.Any(value => value > offset) ||
            (estimatedPages.HasValue && page < estimatedPages.Value);
        if (html.Contains("Just a moment", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("cf-chl-", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("Access denied", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Gelbooru returned an access challenge instead of search results. Try again later or use an authenticated API key.");
        return new GallerySearchPage(results, page, hasNextPage,
            estimatedCount, IsTotalCountExact: false, TotalPages: estimatedPages);
    }

    public override async Task<string> DownloadResumableAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.DownloadResumableAsync(post, destinationDirectory, progress, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            var candidates = await ResolveOriginalMediaUrlsAsync(post, cancellationToken);
            HttpRequestException lastNotFound = ex;
            foreach (var candidate in candidates)
            {
                var correctedPost = post with
                {
                    FileUrl = candidate.AbsoluteUri,
                    FileExtension = Path.GetExtension(candidate.AbsolutePath) is { Length: > 1 } extension
                        ? extension : post.FileExtension
                };
                try
                {
                    return await base.DownloadResumableAsync(correctedPost, destinationDirectory, progress, cancellationToken);
                }
                catch (HttpRequestException retryError) when (retryError.StatusCode == HttpStatusCode.NotFound)
                {
                    lastNotFound = retryError;
                }
            }

            if (!string.IsNullOrWhiteSpace(post.SampleUrl) &&
                Uri.TryCreate(post.SampleUrl, UriKind.Absolute, out var sampleUri) &&
                sampleUri.Scheme == Uri.UriSchemeHttps &&
                !string.Equals(sampleUri.AbsoluteUri, post.FileUrl, StringComparison.OrdinalIgnoreCase))
            {
                var samplePost = post with
                {
                    FileUrl = sampleUri.AbsoluteUri,
                    FileExtension = Path.GetExtension(sampleUri.AbsolutePath) is { Length: > 1 } sampleExtension
                        ? sampleExtension : post.FileExtension,
                    IsSample = true
                };
                try
                {
                    return await base.DownloadResumableAsync(samplePost, destinationDirectory, progress, cancellationToken);
                }
                catch (HttpRequestException sampleError) when (sampleError.StatusCode == HttpStatusCode.NotFound)
                {
                    lastNotFound = sampleError;
                }
            }
            throw new HttpRequestException(
                $"Gelbooru post #{post.Id}: indexed original, alternate URLs and sample returned 404. URL: {post.FileUrl}",
                lastNotFound, HttpStatusCode.NotFound);
        }
    }

    public override async Task<string> DownloadWithProgressAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.DownloadWithProgressAsync(post, destinationDirectory, progress, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            var candidates = await ResolveOriginalMediaUrlsAsync(post, cancellationToken);
            HttpRequestException lastNotFound = ex;
            foreach (var candidate in candidates)
            {
                var correctedPost = post with
                {
                    FileUrl = candidate.AbsoluteUri,
                    FileExtension = Path.GetExtension(candidate.AbsolutePath) is { Length: > 1 } extension
                        ? extension
                        : post.FileExtension
                };
                try
                {
                    return await base.DownloadWithProgressAsync(correctedPost, destinationDirectory, progress, cancellationToken);
                }
                catch (HttpRequestException retryError) when (retryError.StatusCode == HttpStatusCode.NotFound)
                {
                    lastNotFound = retryError;
                }
            }

            if (!string.IsNullOrWhiteSpace(post.SampleUrl) &&
                Uri.TryCreate(post.SampleUrl, UriKind.Absolute, out var sampleUri) &&
                sampleUri.Scheme == Uri.UriSchemeHttps &&
                !string.Equals(sampleUri.AbsoluteUri, post.FileUrl, StringComparison.OrdinalIgnoreCase))
            {
                var samplePost = post with
                {
                    FileUrl = sampleUri.AbsoluteUri,
                    FileExtension = Path.GetExtension(sampleUri.AbsolutePath) is { Length: > 1 } sampleExtension
                        ? sampleExtension
                        : post.FileExtension,
                    IsSample = true
                };
                try
                {
                    return await base.DownloadWithProgressAsync(samplePost, destinationDirectory, progress, cancellationToken);
                }
                catch (HttpRequestException sampleError) when (sampleError.StatusCode == HttpStatusCode.NotFound)
                {
                    lastNotFound = sampleError;
                }
            }

            throw new HttpRequestException(
                $"Gelbooru post #{post.Id}: the indexed original, post-page candidates and sample returned 404. Indexed URL: {post.FileUrl}",
                lastNotFound, HttpStatusCode.NotFound);
        }
    }

    /// <summary>Returns alternative original-media URLs discovered on the post page after the indexed URL fails.</summary>
    public override async Task<IReadOnlyList<Uri>> ResolveOriginalMediaUrlsAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        var candidates = new List<Uri>();
        string detailHtml;
        try
        {
            detailHtml = await GetTextAsync(
                $"index.php?page=post&s=view&id={post.Id}", cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return candidates;
        }

        var imageElement = System.Text.RegularExpressions.Regex.Match(detailHtml,
            """<(?:a|img)\b(?=[^>]*\bid=["']image["'])[^>]*>""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!imageElement.Success) return candidates;

        var imageElements = new List<string> { imageElement.Value };
        if (imageElement.Value.StartsWith("<a", StringComparison.OrdinalIgnoreCase))
        {
            var imageContainer = System.Text.RegularExpressions.Regex.Match(detailHtml,
                """<a\b(?=[^>]*\bid=["']image["'])[^>]*>.*?</a>""",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase |
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (imageContainer.Success)
            {
                var nestedImage = System.Text.RegularExpressions.Regex.Match(imageContainer.Value,
                    """<img\b[^>]*>""",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (nestedImage.Success) imageElements.Add(nestedImage.Value);
            }
        }

        var urlAttributes = new[] { "href", "src", "data-src", "data-original" };
        foreach (var element in imageElements)
            foreach (var attribute in urlAttributes)
            {
                var value = System.Text.RegularExpressions.Regex.Match(element,
                    $@"{attribute}\s*=\s*[""'](?<url>[^""']+)[""']",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!value.Success) continue;
                var originalUrl = System.Net.WebUtility.HtmlDecode(value.Groups["url"].Value);
                if (!Uri.TryCreate(BaseUri, originalUrl, out var originalUri) ||
                    originalUri.Scheme != Uri.UriSchemeHttps ||
                    string.Equals(originalUri.AbsoluteUri, post.FileUrl, StringComparison.OrdinalIgnoreCase) ||
                    candidates.Any(x => string.Equals(x.AbsoluteUri, originalUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                    continue;
                candidates.Add(originalUri);
            }

        return candidates;
    }

    private GallerySearchPage ParseJsonPosts(JsonElement root, int page, int requestedLimit)
    {
        if (root.ValueKind == JsonValueKind.String)
            throw new InvalidDataException($"Gelbooru API error: {root.GetString()}");

        JsonElement posts = default;
        if (root.ValueKind == JsonValueKind.Array)
            posts = root;
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("error", out var error))
                throw new InvalidDataException($"Gelbooru API error: {error}");
            if (root.TryGetProperty("post", out var value))
                posts = value;
        }

        var results = new List<GalleryPost>();
        if (posts.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in posts.EnumerateArray())
            {
                var post = MapJsonPost(item);
                if (post is not null) results.Add(post);
            }
        }
        else if (posts.ValueKind == JsonValueKind.Object)
        {
            var post = MapJsonPost(posts);
            if (post is not null) results.Add(post);
        }
        else if (posts.ValueKind != JsonValueKind.Undefined && posts.ValueKind != JsonValueKind.Null)
        {
            throw new InvalidDataException("Gelbooru returned an unsupported DAPI post shape.");
        }

        long? totalCount = null;
        if (root.ValueKind == JsonValueKind.Object &&
            (root.TryGetProperty("@attributes", out var attributes) || root.TryGetProperty("attributes", out attributes)) &&
            attributes.ValueKind == JsonValueKind.Object)
            totalCount = Number(attributes, "count");

        var totalPages = totalCount.HasValue
            ? Math.Max(1, (int)Math.Ceiling(totalCount.Value / (double)Math.Clamp(requestedLimit, 1, 100)))
            : (int?)null;
        return new GallerySearchPage(results, page,
            results.Count >= Math.Clamp(requestedLimit, 1, 100), totalCount, totalCount.HasValue, totalPages);
    }

    private GalleryPost? MapJsonPost(JsonElement item)
    {
        var preview = String(item, "preview_url") ?? String(item, "sample_url");
        var sampleUrl = ResolveMedia(String(item, "sample_url"))?.AbsoluteUri;
        var fileUrl = String(item, "file_url");
        if (string.IsNullOrWhiteSpace(fileUrl) && !string.IsNullOrWhiteSpace(preview))
            fileUrl = preview.Replace("/thumbnails/", "/images/", StringComparison.OrdinalIgnoreCase)
                .Replace("thumbnail_", string.Empty, StringComparison.OrdinalIgnoreCase);

        var imageName = String(item, "image");
        var post = CreatePost(Number(item, "id"), fileUrl, preview, SplitTags(String(item, "tags")),
            (int?)Number(item, "width"), (int?)Number(item, "height"),
            Number(item, "file_size"), String(item, "rating"),
            imageName is null ? Path.GetExtension(fileUrl) : Path.GetExtension(imageName));
        return post is null ? null : post with { SampleUrl = sampleUrl };
    }

    private GallerySearchPage ParseXmlPosts(string xml, int page, int requestedLimit)
    {
        var document = System.Xml.Linq.XDocument.Parse(xml);
        var root = document.Root;
        if (root is null) return new GallerySearchPage([], page, false);
        var error = root.Element("error")?.Value ?? root.Element("response")?.Attribute("reason")?.Value;
        if (!string.IsNullOrWhiteSpace(error)) throw new InvalidDataException($"Gelbooru API error: {error}");

        IEnumerable<System.Xml.Linq.XElement> elements = root.Name.LocalName == "post"
            ? new[] { root }
            : root.Descendants().Where(x => x.Name.LocalName == "post");
        var results = new List<GalleryPost>();
        foreach (var item in elements)
        {
            string? Attr(string name) => item.Attribute(name)?.Value;
            var preview = Attr("preview_url") ?? Attr("sample_url");
            var sampleUrl = ResolveMedia(Attr("sample_url"))?.AbsoluteUri;
            var fileUrl = Attr("file_url");
            if (string.IsNullOrWhiteSpace(fileUrl) && !string.IsNullOrWhiteSpace(preview))
                fileUrl = preview.Replace("/thumbnails/", "/images/", StringComparison.OrdinalIgnoreCase)
                    .Replace("thumbnail_", string.Empty, StringComparison.OrdinalIgnoreCase);
            var imageName = Attr("image");
            var post = CreatePost(long.TryParse(Attr("id"), out var id) ? id : null,
                fileUrl, preview, SplitTags(Attr("tags")),
                int.TryParse(Attr("width"), out var width) ? width : null,
                int.TryParse(Attr("height"), out var height) ? height : null,
                long.TryParse(Attr("file_size"), out var size) ? size : null,
                Attr("rating"), imageName is null ? Path.GetExtension(fileUrl) : Path.GetExtension(imageName));
            if (post is not null) results.Add(post with { SampleUrl = sampleUrl });
        }

        var totalCount = long.TryParse(root.Attribute("count")?.Value, out var count) ? count : (long?)null;
        var totalPages = totalCount.HasValue
            ? Math.Max(1, (int)Math.Ceiling(totalCount.Value / (double)Math.Clamp(requestedLimit, 1, 100)))
            : (int?)null;
        return new GallerySearchPage(results, page,
            results.Count >= Math.Clamp(requestedLimit, 1, 100), totalCount, totalCount.HasValue, totalPages);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2) return [];
        var url = AddApiCredentials($"index.php?page=dapi&s=tag&q=index&json=1&limit=12&name_pattern={Uri.EscapeDataString(prefix + "%")}&orderby=count&order=DESC");
        try
        {
            using var json = await GetJsonAsync(url, cancellationToken);
            var root = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement :
                json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("tag", out var tags) ? tags : default;
            if (root.ValueKind != JsonValueKind.Array) return [];
            return root.EnumerateArray().Select(x => String(x, "name"))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray()!;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return [];
        }
    }
}
