using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// E-Hentai HTML gallery provider. Search results represent galleries; downloading a queued
/// gallery enumerates its image pages and stores every image in a dedicated subdirectory.
/// Login-only ExHentai galleries are not supported by this public provider.
/// </summary>
public sealed class EHentaiGalleryProvider(HttpClient? client = null)
    : BooruGalleryProviderBase("e-hentai", "E-Hentai", "https://e-hentai.org", client), IGallerySingleImageProvider, IGalleryArchiveCompletionProvider
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, string>> _searchPageUrls = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, SearchPageCacheEntry>> _searchPageHtml = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _searchQueryGates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ViewerGalleryCache> _viewerGalleryCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _viewerCacheGate = new(1, 1);
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private long _lastRequestTimestamp;
    private static readonly object DiagnosticLogSync = new();
    private static readonly string DiagnosticLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PictureMobver", "logs", "e-hentai-diagnostics.jsonl");
    private static readonly string FallbackDiagnosticLogPath = Path.Combine(
        AppContext.BaseDirectory, "logs", "e-hentai-diagnostics.jsonl");

    static EHentaiGalleryProvider()
    {
        Trace("diagnostics.initialized", new
        {
            primaryLogPath = DiagnosticLogPath,
            fallbackLogPath = FallbackDiagnosticLogPath,
            processId = Environment.ProcessId
        });
    }

    private static void Trace(string stage, object? data = null)
    {
        var line = JsonSerializer.Serialize(new
        {
            timestampUtc = DateTimeOffset.UtcNow,
            processId = Environment.ProcessId,
            stage,
            data
        }) + Environment.NewLine;

        lock (DiagnosticLogSync)
        {
            try
            {
                AppendDiagnosticLine(DiagnosticLogPath, line);
                return;
            }
            catch (Exception primaryError)
            {
                try
                {
                    var fallbackLine = JsonSerializer.Serialize(new
                    {
                        timestampUtc = DateTimeOffset.UtcNow,
                        processId = Environment.ProcessId,
                        stage = "diagnostics.primary_write_failed",
                        data = new
                        {
                            requestedStage = stage,
                            primaryPath = DiagnosticLogPath,
                            exception = primaryError.GetType().FullName,
                            message = primaryError.Message
                        }
                    }) + Environment.NewLine;
                    AppendDiagnosticLine(FallbackDiagnosticLogPath, fallbackLine);
                    AppendDiagnosticLine(FallbackDiagnosticLogPath, line);
                }
                catch
                {
                    System.Diagnostics.Trace.WriteLine(
                        $"E-Hentai diagnostics write failed for '{stage}': {primaryError}");
                }
            }
        }
    }

    private static void AppendDiagnosticLine(string path, string line)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        File.AppendAllText(path, line);
    }

    protected override void OnHttpRequestStarting(HttpRequestMessage request) =>
        Trace("http.request", new
        {
            method = request.Method.Method,
            url = request.RequestUri?.AbsoluteUri,
            host = request.RequestUri?.Host,
            referer = request.Headers.Referrer?.AbsoluteUri,
            accept = string.Join(",", request.Headers.Accept.Select(x => x.ToString())),
            userAgent = string.Join(" ", request.Headers.UserAgent.Select(x => x.ToString())),
            range = request.Headers.Range?.ToString()
        });

    protected override void OnHttpResponseReceived(HttpRequestMessage request, HttpResponseMessage response) =>
        Trace("http.response", new
        {
            method = request.Method.Method,
            url = request.RequestUri?.AbsoluteUri,
            status = (int)response.StatusCode,
            reason = response.ReasonPhrase,
            contentType = response.Content.Headers.ContentType?.ToString(),
            contentLength = response.Content.Headers.ContentLength,
            retryAfter = response.Headers.RetryAfter?.ToString(),
            location = response.Headers.Location?.ToString()
        });

    protected override void OnHttpRequestFailed(HttpRequestMessage request, Exception exception) =>
        Trace("http.error", new
        {
            method = request.Method.Method,
            url = request.RequestUri?.AbsoluteUri,
            exception = exception.GetType().FullName,
            message = exception.Message
        });

    public override bool SupportsResumableTransfer => false;

    public bool IsArchiveDownloadComplete(GalleryPost post, string destinationDirectory)
    {
        var galleryDirectory = Path.Combine(destinationDirectory, $"e-hentai_{post.Id}");
        var manifestPath = Path.Combine(destinationDirectory, $"e-hentai_{post.Id}.manifest.json");
        if (!Directory.Exists(galleryDirectory) || !File.Exists(manifestPath)) return false;

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = document.RootElement;
            if (!root.TryGetProperty("completed", out var completed) || !completed.GetBoolean())
                return false;
            var expected = root.TryGetProperty("expectedImages", out var count) && count.ValueKind == System.Text.Json.JsonValueKind.Number
                ? count.GetInt32()
                : (int?)null;
            var processed = root.TryGetProperty("processedImages", out var processedValue) &&
                processedValue.ValueKind == System.Text.Json.JsonValueKind.Number
                ? processedValue.GetInt32()
                : -1;
            var imageIndices = new HashSet<int>();
            foreach (var file in Directory.EnumerateFiles(galleryDirectory))
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    Path.GetFileName(file), @"^(?<index>\d{4,})\.[a-z0-9]+$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!match.Success || !int.TryParse(match.Groups["index"].Value, out var index))
                    continue;
                if (new FileInfo(file).Length > 0)
                    imageIndices.Add(index);
            }
            var imageCount = imageIndices.Count;
            return imageCount > 0 &&
                processed == imageCount &&
                (!expected.HasValue || imageCount == expected.Value) &&
                Enumerable.Range(1, imageCount).All(imageIndices.Contains);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return false;
        }
    }


    protected override async ValueTask BeforeRequestAsync(CancellationToken cancellationToken)
    {
        await _requestGate.WaitAsync(cancellationToken);
        try
        {
            var elapsed = _lastRequestTimestamp == 0
                ? TimeSpan.Zero
                : System.Diagnostics.Stopwatch.GetElapsedTime(_lastRequestTimestamp);
            var delay = TimeSpan.FromMilliseconds(500) - elapsed;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
            _lastRequestTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        finally { _requestGate.Release(); }
    }

    protected override void ConfigureRequest(HttpRequestMessage request)
    {
        request.Headers.Referrer = BaseUri;
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124.0.0.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
    }

    private async Task<string> GetEHtmlAsync(string url, CancellationToken cancellationToken)
    {
        Trace("html.fetch.begin", new { url });
        var html = await GetTextAsync(url, cancellationToken);
        Trace("html.fetch.complete", new { url, characters = html.Length, bytes = System.Text.Encoding.UTF8.GetByteCount(html) });
        var normalized = System.Net.WebUtility.HtmlDecode(html);
        if (normalized.Contains("509 bandwidth limit", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("bandwidth limit exceeded", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("exceeded your bandwidth", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("temporarily unavailable due to bandwidth", StringComparison.OrdinalIgnoreCase))
        {
            throw new GalleryHttpException(
                "E-Hentai returned its 509 bandwidth/quota page instead of gallery content.",
                (HttpStatusCode)509);
        }
        return html;
    }

    private Uri ResolveSitePage(string value)
    {
        var uri = new Uri(BaseUri, value);
        if (uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals(BaseUri.Host, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("E-Hentai returned an unexpected gallery page URL.");
        return uri;
    }

    public override async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var searchStarted = System.Diagnostics.Stopwatch.StartNew();
        Trace("search.begin", new { request.Tags, requestedPage = request.Page, normalizedPage = page, request.PageSize });
        var searchParts = (request.Tags ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var category = searchParts.FirstOrDefault(x => x.StartsWith("cats:", StringComparison.OrdinalIgnoreCase))?[5..] ?? "0";
        var search = string.Join(' ', searchParts.Where(x => !x.StartsWith("cats:", StringComparison.OrdinalIgnoreCase)));
        var query = Uri.EscapeDataString(search);
        var searchKey = $"{category}|{search}";
        var firstUrl = $"/?f_cats={Uri.EscapeDataString(category)}&f_search={query}";
        var pageUrls = _searchPageUrls.GetOrAdd(searchKey, _ => new ConcurrentDictionary<int, string>());
        var pageHtml = _searchPageHtml.GetOrAdd(searchKey, _ => new ConcurrentDictionary<int, SearchPageCacheEntry>());
        var queryGate = _searchQueryGates.GetOrAdd(searchKey, _ => new SemaphoreSlim(1, 1));

        string html = string.Empty;
        var reachedEnd = false;
        await queryGate.WaitAsync(cancellationToken);
        try
        {
            var currentUrl = firstUrl;
            for (var currentPage = 1; currentPage <= page; currentPage++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pageHtml.TryGetValue(currentPage, out var cached) &&
                    DateTimeOffset.UtcNow - cached.FetchedAt < TimeSpan.FromMinutes(3))
                {
                    html = cached.Html;
                    Trace("search.page.cache_hit", new { currentPage, url = pageUrls.GetValueOrDefault(currentPage), characters = html.Length });
                }
                else
                {
                    Trace("search.page.cache_miss", new { currentPage });
                    if (currentPage == 1)
                    {
                        currentUrl = firstUrl;
                        pageUrls[1] = firstUrl;
                    }
                    else
                    {
                        if (!pageHtml.TryGetValue(currentPage - 1, out var previous))
                            throw new InvalidDataException($"E-Hentai search page {currentPage - 1} was not cached.");

                        var next = System.Text.RegularExpressions.Regex.Match(
                            previous.Html,
                            @"<a\b[^>]*\bid=[""']unext[""'][^>]*\bhref=[""'](?<url>[^""']+)[""']",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
                        if (!next.Success)
                        {
                            reachedEnd = true;
                            html = string.Empty;
                            break;
                        }

                        currentUrl = ResolveSitePage(System.Net.WebUtility.HtmlDecode(next.Groups["url"].Value)).AbsoluteUri;
                        if (pageUrls.TryGetValue(currentPage, out var knownUrl) &&
                            !knownUrl.Equals(currentUrl, StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (var stalePage in pageHtml.Keys.Where(key => key >= currentPage))
                                pageHtml.TryRemove(stalePage, out _);
                            foreach (var stalePage in pageUrls.Keys.Where(key => key >= currentPage))
                                pageUrls.TryRemove(stalePage, out _);
                        }
                        pageUrls[currentPage] = currentUrl;
                        Trace("search.cursor.resolved", new { currentPage, url = currentUrl });
                    }

                    try
                    {
                        html = await GetEHtmlAsync(currentUrl, cancellationToken);
                    }
                    catch (HttpRequestException ex)
                    {
                        throw new HttpRequestException(
                            $"E-Hentai search page {currentPage} failed. URL: {currentUrl}. The pagination cursor may have expired or the site rejected the request.",
                            ex, ex.StatusCode);
                    }

                    pageHtml[currentPage] = new SearchPageCacheEntry(html, DateTimeOffset.UtcNow);
                    Trace("search.page.cached", new { currentPage, url = currentUrl, characters = html.Length });
                }

                if (currentPage < page)
                {
                    var next = System.Text.RegularExpressions.Regex.Match(
                        html,
                        @"<a\b[^>]*\bid=[""']unext[""'][^>]*\bhref=[""'](?<url>[^""']+)[""']",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
                    if (!next.Success)
                    {
                        reachedEnd = true;
                        html = string.Empty;
                        break;
                    }

                    var nextUrl = ResolveSitePage(System.Net.WebUtility.HtmlDecode(next.Groups["url"].Value)).AbsoluteUri;
                    if (pageUrls.TryGetValue(currentPage + 1, out var knownNextUrl) &&
                        !knownNextUrl.Equals(nextUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var stalePage in pageHtml.Keys.Where(key => key >= currentPage + 1))
                            pageHtml.TryRemove(stalePage, out _);
                        foreach (var stalePage in pageUrls.Keys.Where(key => key >= currentPage + 1))
                            pageUrls.TryRemove(stalePage, out _);
                    }
                    if (nextUrl.Equals(currentUrl, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"E-Hentai search returned a repeated cursor at page {currentPage}: {nextUrl}");
                    pageUrls[currentPage + 1] = nextUrl;
                }
            }
        }
        finally
        {
            queryGate.Release();
        }

        if (reachedEnd || string.IsNullOrEmpty(html))
        {
            Trace("search.end", new { page, reachedEnd, elapsedMs = searchStarted.ElapsedMilliseconds });
            return new GallerySearchPage([], page, false);
        }

        var results = new List<GalleryPost>();
        const string galleryLinkPattern = @"href=[""'](?<url>(?:(?:https?:)?//[^""']+)?/g/(?<id>\d+)/(?<token>[^/""']+)/?)[^""']*[""']";

        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
            html, galleryLinkPattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (!long.TryParse(match.Groups["id"].Value, out var id))
                continue;

            var rowStart = html.LastIndexOf("<tr", match.Index, StringComparison.OrdinalIgnoreCase);
            var rowEnd = html.IndexOf("</tr>", match.Index, StringComparison.OrdinalIgnoreCase);
            var row = rowStart >= 0 && rowEnd > rowStart ? html.Substring(rowStart, rowEnd + 5 - rowStart) : match.Value;
            var galleryUrl = ResolveSitePage(System.Net.WebUtility.HtmlDecode(match.Groups["url"].Value)).AbsoluteUri;
            var titleMatch = System.Text.RegularExpressions.Regex.Match(
                row,
                @"<[^>]*class=[""'][^""']*\bglink\b[^""']*[""'][^>]*>(?<title>.*?)</[^>]+>",
                System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var title = System.Net.WebUtility.HtmlDecode(
                System.Text.RegularExpressions.Regex.Replace(titleMatch.Groups["title"].Value, @"<.*?>", string.Empty)).Trim();
            if (string.IsNullOrWhiteSpace(title))
                title = $"Gallery {id}";

            string? preview = null;
            var imageTag = System.Text.RegularExpressions.Regex.Match(
                row, @"<img\b[^>]*>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
            if (imageTag.Success)
            {
                foreach (var attribute in new[] { "data-src", "src" })
                {
                    var attributeMatch = System.Text.RegularExpressions.Regex.Match(
                        imageTag.Value, $@"(?<![\w-]){attribute}\s*=\s*[""'](?<url>[^""']+)[""']",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!attributeMatch.Success) continue;
                    var candidate = System.Net.WebUtility.HtmlDecode(attributeMatch.Groups["url"].Value).Trim();
                    if (candidate.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                        candidate.Contains("blank.gif", StringComparison.OrdinalIgnoreCase))
                        continue;
                    preview = ResolveMedia(candidate)?.AbsoluteUri;
                    if (preview is not null) break;
                }
            }

            results.Add(new GalleryPost(SourceId, id, preview ?? galleryUrl, galleryUrl,
                [title], null, null, null, "gallery", ".html"));
        }

        Trace("search.parsed", new { page, galleries = results.Count, htmlCharacters = html.Length });
        var hasNextPage = System.Text.RegularExpressions.Regex.IsMatch(
            html, @"<a\b[^>]*\bid=[""']unext[""'][^>]*\bhref=[""']",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);

        Trace("search.complete", new { page, galleries = results.Count, hasNextPage, elapsedMs = searchStarted.ElapsedMilliseconds });
        return new GallerySearchPage(results.Take(Math.Clamp(request.PageSize, 1, 100)).ToArray(), page, hasNextPage);
    }

    public override Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public async Task<int?> GetViewerMediaCountAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        var cache = await EnsureViewerGalleryCacheAsync(post, 0, cancellationToken);
        return cache.ExpectedCount ?? (cache.IsComplete ? cache.ImagePageUrls.Count : null);
    }

    public async Task<Stream> OpenViewerReadAsync(
        GalleryPost post, CancellationToken cancellationToken = default) =>
        await OpenViewerReadAsync(post, 0, cancellationToken);

    public async Task<Stream> OpenViewerReadAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
    {
        if (mediaIndex < 0) throw new ArgumentOutOfRangeException(nameof(mediaIndex));
        var cache = await EnsureViewerGalleryCacheAsync(post, mediaIndex, cancellationToken);
        if (mediaIndex >= cache.ImagePageUrls.Count)
            throw new InvalidDataException($"E-Hentai gallery has no image at index {mediaIndex + 1}.");
        return await OpenResolvedImageReadAsync(cache.ImagePageUrls[mediaIndex], cancellationToken);
    }

    private async Task<ViewerGalleryCache> EnsureViewerGalleryCacheAsync(
        GalleryPost post, int targetIndex, CancellationToken cancellationToken)
    {
        var key = post.FileUrl;
        await _viewerCacheGate.WaitAsync(cancellationToken);
        try
        {
            if (!_viewerGalleryCache.TryGetValue(key, out var cache))
            {
                var galleryUrl = ResolveSitePage(post.FileUrl).AbsoluteUri;
                Trace("viewer.gallery_cache.miss", new { galleryId = post.Id, galleryUrl, targetIndex });
                var html = await GetEHtmlAsync(galleryUrl, cancellationToken);
                var countMatch = System.Text.RegularExpressions.Regex.Match(
                    html, @">(?<count>[0-9,]+) pages?</",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var expectedCount = int.TryParse(
                    countMatch.Groups["count"].Value.Replace(",", string.Empty),
                    out var count) ? count : (int?)null;
                cache = new ViewerGalleryCache
                {
                    NextGalleryPageUrl = galleryUrl,
                    ExpectedCount = expectedCount
                };
                _viewerGalleryCache[key] = cache;
                AppendViewerImagePages(cache, html);
                cache.NextGalleryPageUrl = GetNextGalleryPageUrl(html);
                Trace("viewer.gallery_cache.initialized", new
                {
                    galleryId = post.Id, expectedCount = cache.ExpectedCount,
                    discoveredImagePages = cache.ImagePageUrls.Count, nextPageUrl = cache.NextGalleryPageUrl
                });
            }
            else
            {
                Trace("viewer.gallery_cache.hit", new
                {
                    galleryId = post.Id, targetIndex,
                    discoveredImagePages = cache.ImagePageUrls.Count, nextPageUrl = cache.NextGalleryPageUrl
                });
            }

            while (cache.ImagePageUrls.Count <= targetIndex &&
                   !cache.IsComplete &&
                   cache.NextGalleryPageUrl is { } nextUrl)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Trace("viewer.gallery_page.fetch", new { galleryId = post.Id, url = nextUrl });
                var html = await GetEHtmlAsync(nextUrl, cancellationToken);
                var previousCount = cache.ImagePageUrls.Count;
                AppendViewerImagePages(cache, html);
                Trace("viewer.gallery_page.parsed", new
                {
                    galleryId = post.Id, url = nextUrl,
                    addedImagePages = cache.ImagePageUrls.Count - previousCount,
                    totalImagePages = cache.ImagePageUrls.Count
                });
                var next = GetNextGalleryPageUrl(html);
                cache.NextGalleryPageUrl = next;
                if (next is null) cache.IsComplete = true;
                if (cache.ExpectedCount.HasValue &&
                    cache.ImagePageUrls.Count >= cache.ExpectedCount.Value)
                {
                    cache.IsComplete = true;
                    cache.NextGalleryPageUrl = null;
                }
            }

            if (cache.NextGalleryPageUrl is null) cache.IsComplete = true;
            return cache;
        }
        finally { _viewerCacheGate.Release(); }
    }

    private void AppendViewerImagePages(ViewerGalleryCache cache, string html)
    {
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
            html, @"href=""(?<url>(?:(?:https?:)?//[^""]+)?/s/[^""]+)""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            var url = ResolveSitePage(System.Net.WebUtility.HtmlDecode(match.Groups["url"].Value)).AbsoluteUri;
            if (cache.ImagePageUrlSet.Add(url))
                cache.ImagePageUrls.Add(url);
        }
    }

    private string? GetNextGalleryPageUrl(string html)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            html, @"<a\b[^>]*\bid=""unext""[^>]*\bhref=""(?<url>[^""]+)""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success
            ? ResolveSitePage(System.Net.WebUtility.HtmlDecode(match.Groups["url"].Value)).AbsoluteUri
            : null;
    }

    private sealed record SearchPageCacheEntry(string Html, DateTimeOffset FetchedAt);

    private sealed class ViewerGalleryCache
    {
        public List<string> ImagePageUrls { get; } = [];
        public HashSet<string> ImagePageUrlSet { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? NextGalleryPageUrl { get; set; }
        public int? ExpectedCount { get; set; }
        public bool IsComplete { get; set; }
    }

    /// <summary>Opens an E-Hentai image page (/s/...) and returns the URL of the full image on it.</summary>
    private async Task<IReadOnlyList<Uri>> ResolveImageUrisAsync(string imagePageUrl, CancellationToken cancellationToken)
    {
        Trace("image.resolve.begin", new { imagePageUrl });
        var imageHtml = await GetEHtmlAsync(imagePageUrl, cancellationToken);
        var imageTag = System.Text.RegularExpressions.Regex.Match(
            imageHtml,
            @"<img\b(?=[^>]*\bid\s*=\s*[""']img[""'])[^>]*>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.Singleline);

        var candidates = new List<string>();
        if (imageTag.Success)
        {
            // Match the working Rust provider first: the actual image is exposed by
            // img#img src. Lazy-load attributes are fallbacks, not higher-priority URLs.
            // Prefer srcset before data-src only when src is absent or points to the page itself.
            foreach (var attribute in new[] { "src", "srcset", "data-src" })
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    imageTag.Value,
                    $@"(?<![\w-]){attribute}\s*=\s*[""'](?<value>[^""']+)[""']",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!match.Success) continue;

                var value = System.Net.WebUtility.HtmlDecode(match.Groups["value"].Value).Trim();
                if (attribute == "srcset")
                    value = value.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(item => item.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
                        .FirstOrDefault(item => !string.IsNullOrWhiteSpace(item)) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(value)) candidates.Add(value);
            }
        }

        // Some page variants expose the original through Open Graph metadata.
        var ogImage = System.Text.RegularExpressions.Regex.Match(
            imageHtml,
            @"<meta\b(?=[^>]*\bproperty\s*=\s*[""']og:image[""'])(?=[^>]*\bcontent\s*=\s*[""'](?<url>[^""']+)[""'])[^>]*>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.Singleline);
        if (ogImage.Success)
            candidates.Add(System.Net.WebUtility.HtmlDecode(ogImage.Groups["url"].Value).Trim());

        var resolved = new List<Uri>();
        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(new Uri(imagePageUrl), candidate, out var mediaUri))
                continue;
            if (mediaUri.Scheme != Uri.UriSchemeHttps ||
                mediaUri.Host.Equals(BaseUri.Host, StringComparison.OrdinalIgnoreCase) ||
                mediaUri.AbsolutePath.Contains("/s/", StringComparison.OrdinalIgnoreCase) ||
                mediaUri.AbsolutePath.Contains("/g/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!resolved.Any(existing => existing == mediaUri))
                resolved.Add(mediaUri);
        }

        if (resolved.Count == 0)
        {
            Trace("image.resolve.failed", new { imagePageUrl, htmlCharacters = imageHtml.Length, rawCandidates = candidates });
            throw new InvalidDataException(
                $"E-Hentai did not expose a usable external image URL on {imagePageUrl}. " +
                "The image page may be showing a login, access, or hotlink challenge.");
        }
        Trace("image.resolve.complete", new
        {
            imagePageUrl, htmlCharacters = imageHtml.Length,
            rawCandidates = candidates, resolvedCandidates = resolved.Select(x => x.AbsoluteUri).ToArray()
        });
        return resolved;
    }

    private async Task<Stream> OpenResolvedImageReadAsync(
        string imagePageUrl, CancellationToken cancellationToken)
    {
        var candidates = await ResolveImageUrisAsync(imagePageUrl, cancellationToken);
        return await OpenResolvedImageReadAsync(imagePageUrl, candidates, cancellationToken);
    }

    private async Task<Stream> OpenResolvedImageReadAsync(
        string imagePageUrl, IReadOnlyList<Uri> candidates, CancellationToken cancellationToken)
    {
        Trace("image.download.begin", new { imagePageUrl, candidateCount = candidates.Count });
        Exception? lastError = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Trace("image.download.candidate", new { imagePageUrl, candidate = candidate.AbsoluteUri });
                var stream = await OpenReadWithRefererAsync(candidate, new Uri(imagePageUrl), cancellationToken);
                Trace("image.download.opened", new { imagePageUrl, candidate = candidate.AbsoluteUri });
                return stream;
            }
            catch (Exception ex) when (ex is InvalidDataException or HttpRequestException)
            {
                lastError = ex;
                Trace("image.download.candidate_failed", new
                {
                    imagePageUrl, candidate = candidate.AbsoluteUri,
                    exception = ex.GetType().Name, message = ex.Message
                });
            }
        }

        throw new InvalidDataException(
            $"All {candidates.Count} image host candidate(s) failed for {imagePageUrl}.",
            lastError);
    }

    /// <summary>
    /// Downloads only the first image of a gallery (the one its listing preview was taken from) instead of
    /// the whole gallery: gallery page -> first /s/ image page -> full image.
    /// </summary>
    public async Task<string> DownloadSingleImageAsync(
        GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var existing = Directory.EnumerateFiles(destinationDirectory, $"e-hentai_{post.Id}.*")
            .FirstOrDefault(path =>
                !path.EndsWith(".part", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase) &&
                new FileInfo(path).Length > 0);
        if (existing is not null) return existing;

        var galleryHtml = await GetEHtmlAsync(ResolveSitePage(post.FileUrl).AbsoluteUri, cancellationToken);
        var firstImagePage = System.Text.RegularExpressions.Regex.Match(
            galleryHtml, "href=\"(?<url>(?:(?:https?:)?//[^\"]+)?/s/[^\"]+)\"",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!firstImagePage.Success)
            throw new InvalidDataException("E-Hentai gallery contains no accessible image pages.");

        var imagePageUrl = ResolveSitePage(System.Net.WebUtility.HtmlDecode(firstImagePage.Groups["url"].Value)).AbsoluteUri;
        var imageCandidates = await ResolveImageUrisAsync(imagePageUrl, cancellationToken);
        var extension = Path.GetExtension(imageCandidates[0].AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 8) extension = ".jpg";
        var destination = Path.Combine(destinationDirectory, $"e-hentai_{post.Id}{extension}");

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using var source = await OpenResolvedImageReadAsync(imagePageUrl, imageCandidates, cancellationToken);
            await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, 128 * 1024, cancellationToken);
            }

            if (File.Exists(destination)) File.Delete(temporary);
            else File.Move(temporary, destination);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public override Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        DownloadWithProgressAsync(post, destinationDirectory, null, cancellationToken);

    public override async Task<string> DownloadWithProgressAsync(
        GalleryPost post, string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress, CancellationToken cancellationToken = default)
    {
        var archiveStarted = System.Diagnostics.Stopwatch.StartNew();
        Trace("archive.begin", new { galleryId = post.Id, galleryUrl = post.FileUrl, destinationDirectory });
        var galleryDirectory = Path.Combine(destinationDirectory, $"e-hentai_{post.Id}");
        Directory.CreateDirectory(galleryDirectory);
        var galleryUrl = ResolveSitePage(post.FileUrl).AbsoluteUri;
        var pageHtml = await GetEHtmlAsync(galleryUrl, cancellationToken);
        var countMatch = System.Text.RegularExpressions.Regex.Match(
            pageHtml, @">(?<count>[0-9,]+) pages?</",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var expectedCount = int.TryParse(
            countMatch.Groups["count"].Value.Replace(",", string.Empty),
            out var count) ? count : (int?)null;
        Trace("archive.gallery_page.loaded", new { galleryId = post.Id, galleryUrl, expectedCount, htmlCharacters = pageHtml.Length });

        var imageLinkRegex = new System.Text.RegularExpressions.Regex(
            @"href=""(?<url>(?:(?:https?:)?//[^""]+)?/s/[^""]+)""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var nextPageRegex = new System.Text.RegularExpressions.Regex(
            @"<a\b[^>]*\bid=""unext""[^>]*\bhref=""(?<url>[^""]+)""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var seenGalleryPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenImagePages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manifestPath = Path.Combine(destinationDirectory, $"e-hentai_{post.Id}.manifest.json");
        var manifestTemp = manifestPath + ".tmp";
        var started = System.Diagnostics.Stopwatch.StartNew();
        long totalBytes = 0;
        var imageIndex = 0;
        var existingImageIndices = new HashSet<int>();
        foreach (var existingPath in Directory.EnumerateFiles(galleryDirectory))
        {
            var name = Path.GetFileName(existingPath);
            var match = System.Text.RegularExpressions.Regex.Match(name, @"^(?<index>\d{4,})\.[a-z0-9]+$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups["index"].Value, out var existingIndex))
            {
                try
                {
                    if (new FileInfo(existingPath).Length > 0)
                        existingImageIndices.Add(existingIndex);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        var lastCheckpointIndex = 0;

        async Task SaveCheckpointAsync(bool completed)
        {
            var manifest = System.Text.Json.JsonSerializer.Serialize(new
            {
                source = SourceId,
                galleryId = post.Id,
                galleryUrl,
                expectedImages = expectedCount,
                processedImages = imageIndex,
                lastProcessedIndex = imageIndex,
                completed,
                updatedAtUtc = DateTimeOffset.UtcNow
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(manifestTemp, manifest, cancellationToken);
            File.Move(manifestTemp, manifestPath, overwrite: true);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!seenGalleryPages.Add(galleryUrl))
                throw new InvalidDataException("E-Hentai gallery pagination returned a repeated page URL.");
            Trace("archive.gallery_page.processing", new { galleryId = post.Id, galleryUrl, imageIndex, discoveredPages = seenImagePages.Count });

            foreach (System.Text.RegularExpressions.Match link in imageLinkRegex.Matches(pageHtml))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var imagePageUrl = ResolveSitePage(
                    System.Net.WebUtility.HtmlDecode(link.Groups["url"].Value)).AbsoluteUri;
                if (!seenImagePages.Add(imagePageUrl))
                {
                    Trace("archive.image_page.duplicate", new { galleryId = post.Id, imagePageUrl });
                    continue;
                }

                imageIndex++;
                if (existingImageIndices.Contains(imageIndex))
                {
                    Trace("archive.image.skipped_existing", new { galleryId = post.Id, imageIndex, imagePageUrl });
                    continue;
                }
                Trace("archive.image.begin", new { galleryId = post.Id, imageIndex, imagePageUrl });

                var imageCandidates = await ResolveImageUrisAsync(imagePageUrl, cancellationToken);
                var extension = Path.GetExtension(imageCandidates[0].AbsolutePath);
                if (string.IsNullOrWhiteSpace(extension) || extension.Length > 8 ||
                    extension.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '.'))
                    extension = ".jpg";

                var destination = Path.Combine(galleryDirectory, $"{imageIndex:0000}{extension}");
                var temporary = destination + ".part";
                await using var source = await OpenResolvedImageReadAsync(imagePageUrl, cancellationToken);
                await using (var target = new FileStream(
                    temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var buffer = new byte[128 * 1024];
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        totalBytes += read;
                        progress?.Report(new GalleryDownloadProgress(
                            totalBytes, null,
                            totalBytes / Math.Max(started.Elapsed.TotalSeconds, 0.001),
                            SourceId, post.Id));
                    }
                    await target.FlushAsync(cancellationToken);
                    target.Flush(flushToDisk: true);
                }

                if (new FileInfo(temporary).Length == 0)
                    throw new InvalidDataException($"E-Hentai returned an empty image at page {imageIndex}.");
                File.Move(temporary, destination, overwrite: true);
                existingImageIndices.Add(imageIndex);
                Trace("archive.image.saved", new { galleryId = post.Id, imageIndex, destination, bytes = new FileInfo(destination).Length, totalBytes });
                if (imageIndex - lastCheckpointIndex >= 25)
                {
                    await SaveCheckpointAsync(completed: false);
                    lastCheckpointIndex = imageIndex;
                }
            }

            if (imageIndex > lastCheckpointIndex)
            {
                await SaveCheckpointAsync(completed: false);
                lastCheckpointIndex = imageIndex;
            }

            if (expectedCount.HasValue && imageIndex >= expectedCount.Value)
                break;

            var next = nextPageRegex.Match(pageHtml);
            if (!next.Success) break;
            var nextUrl = ResolveSitePage(
                System.Net.WebUtility.HtmlDecode(next.Groups["url"].Value)).AbsoluteUri;
            if (seenGalleryPages.Contains(nextUrl))
                throw new InvalidDataException("E-Hentai gallery pagination loop detected.");

            Trace("archive.pagination.next", new { galleryId = post.Id, from = galleryUrl, to = nextUrl, imageIndex });
            pageHtml = await GetEHtmlAsync(nextUrl, cancellationToken);
            galleryUrl = nextUrl;
        }

        if (imageIndex == 0)
            throw new InvalidDataException("E-Hentai gallery contains no accessible image pages.");
        if (expectedCount.HasValue && imageIndex < expectedCount.Value)
            throw new InvalidDataException(
                $"E-Hentai gallery ended after {imageIndex} of {expectedCount.Value} image pages.");

        await SaveCheckpointAsync(completed: true);
        Trace("archive.complete", new
        {
            galleryId = post.Id, images = imageIndex, totalBytes,
            elapsedMs = archiveStarted.ElapsedMilliseconds, galleryDirectory
        });
        progress?.Report(new GalleryDownloadProgress(
            totalBytes, totalBytes,
            totalBytes / Math.Max(started.Elapsed.TotalSeconds, 0.001),
            SourceId, post.Id, true));
        return galleryDirectory;
    }
}

