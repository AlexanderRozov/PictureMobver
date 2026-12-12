using Microsoft.Extensions.Logging;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Diagnostics;
using PictureMobver.Infrastructure.Serialization;
using PictureMobver.Infrastructure.Sources.ProvidersBase;
using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;

namespace PictureMobver.Infrastructure.Sources.EHentai;

/// <summary>
/// E-Hentai HTML gallery provider. Search results represent galleries; downloading a queued
/// gallery enumerates its image pages and stores every image in a dedicated subdirectory.
/// Login-only ExHentai galleries are not supported by this public provider.
/// </summary>
public sealed class EHentaiGalleryProvider(HttpClient? client = null)
    : BooruGalleryProviderBase("e-hentai", "E-Hentai", "https://e-hentai.org", client),
      IViewerMediaProvider

{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, string>> _searchPageUrls = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, SearchPageCacheEntry>> _searchPageHtml = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _searchQueryGates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ViewerGalleryCache> _viewerGalleryCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _viewerCacheGates = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private long _lastRequestTimestamp;
    private readonly ILogger<EHentaiGalleryProvider> _logger = PictureMobverLogging.CreateLogger<EHentaiGalleryProvider>();

    private void Trace(string stage, object? data = null)
    {
        var details = data?.ToString() ?? string.Empty;
        details = Regex.Replace(details, @"(?<=/s/)[^/""?]+", "[redacted]");
        details = Regex.Replace(details, @"(?<=/g/\d+/)[^/""?]+", "[redacted]");
        details = Regex.Replace(details, @"(https?://[^""\s?]+)\?[^""\s]*", "$1?[query-redacted]");
        _logger.LogDebug("{Stage} {Details}", stage, details);
    }

    public override ProviderCapabilities Capabilities => base.Capabilities with
    {
        SupportsResumableDownloads = true,
        SupportsSingleImageDownload = true,
        SupportsArchiveCompletion = true
    };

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
                if (IsValidImageFile(file))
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
        if (EHentaiHtmlParser.IsBandwidthLimitPage(html))
            throw new GalleryHttpException(
                "E-Hentai returned its 509 bandwidth/quota page instead of gallery content.",
                (HttpStatusCode)509);
        return html;
    }

    private Uri ResolveSitePage(string value) => EHentaiHtmlParser.ResolveSitePage(BaseUri, value);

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

                        var previousNext = EHentaiHtmlParser.GetSearchNextUrl(BaseUri, previous.Html);
                        if (previousNext is null)
                        {
                            reachedEnd = true;
                            html = string.Empty;
                            break;
                        }

                        currentUrl = previousNext;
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
                    catch (GalleryHttpException)
                    {
                        throw;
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
                    var nextUrl = EHentaiHtmlParser.GetSearchNextUrl(BaseUri, html);
                    if (nextUrl is null)
                    {
                        reachedEnd = true;
                        html = string.Empty;
                        break;
                    }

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

        var results = EHentaiHtmlParser.ParseSearchResults(SourceId, BaseUri, html, ResolveMedia);

        Trace("search.parsed", new { page, galleries = results.Count, htmlCharacters = html.Length });
        var hasNextPage = EHentaiHtmlParser.HasSearchNextPage(html);

        Trace("search.complete", new { page, galleries = results.Count, hasNextPage, elapsedMs = searchStarted.ElapsedMilliseconds });
        return new GallerySearchPage(results.Take(Math.Clamp(request.PageSize, 1, 100)).ToArray(), page, hasNextPage);
    }

    public override Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public override Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        // E-Hentai gallery URLs are HTML entry points, not image files. Route generic
        // media reads through the same gallery -> /s/ page -> CDN resolver as the viewer.
        if (TryGetGalleryId(mediaUri, out var galleryId))
        {
            Trace("viewer.read.gallery_url_fallback", new { galleryId, galleryUrl = mediaUri.AbsoluteUri });
            var post = new GalleryPost(SourceId, galleryId, string.Empty, mediaUri.AbsoluteUri,
                [], null, null, null, "gallery", ".html");
            return OpenViewerReadAsync(post, cancellationToken);
        }

        return base.OpenReadAsync(mediaUri, cancellationToken);
    }

    private bool TryGetGalleryId(Uri uri, out long galleryId)
    {
        galleryId = 0;
        if (!uri.IsAbsoluteUri ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals(BaseUri.Host, StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 3 &&
               segments[0].Equals("g", StringComparison.OrdinalIgnoreCase) &&
               long.TryParse(segments[1], out galleryId);
    }

    private static int? ParseExpectedImageCount(string html) => EHentaiHtmlParser.ParseExpectedImageCount(html);

    private static bool IsValidImageFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[12];
            var read = stream.Read(header);
            if (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
                return true;
            if (read >= 8 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
                return true;
            if (read >= 6 && (header[..6].SequenceEqual("GIF87a"u8) || header[..6].SequenceEqual("GIF89a"u8)))
                return true;
            if (read >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8))
                return true;
            if (read >= 2 && header[0] == 0x42 && header[1] == 0x4D)
                return true;
            if (read >= 4 &&
                ((header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0x00) ||
                 (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2A)))
                return true;
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private IEnumerable<string> ExtractImagePageUrls(string html) =>
        EHentaiHtmlParser.ExtractImagePageUrls(BaseUri, html);

    public override async Task<int?> GetViewerMediaCountAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        Trace("viewer.media_count.begin", new { galleryId = post.Id, galleryUrl = post.FileUrl });
        var cache = await EnsureViewerGalleryCacheAsync(post, 0, cancellationToken);
        // The metadata total ("Length: N pages" / "Showing … of N images") is the
        // authority even when only the first listing page is loaded. Falling back to
        // the discovered count here would under-report a large gallery (and make the
        // viewer leave it early) whenever a pager markup variant is not recognized.
        var result = cache.ExpectedCount ?? (cache.IsComplete ? cache.ImagePageUrls.Count : null);
        if (result is null && !cache.IsComplete)
        {
            // No total was exposed by the gallery page. Walk the remaining listing
            // pages so the viewer gets a definite count instead of treating an
            // unknown count as a one-image gallery (which jumps to the next post).
            cache = await EnsureViewerGalleryCacheAsync(post, int.MaxValue, cancellationToken);
            result = cache.ExpectedCount ?? (cache.IsComplete ? cache.ImagePageUrls.Count : null);
        }

        Trace("viewer.media_count.complete", new
        {
            galleryId = post.Id,
            result,
            discoveredImagePages = cache.ImagePageUrls.Count,
            cache.IsComplete
        });
        return result;
    }

    public async Task<Stream> OpenViewerReadAsync(
        GalleryPost post, CancellationToken cancellationToken = default) =>
        await OpenViewerReadAsync(post, 0, cancellationToken);

    public override async Task<Stream> OpenViewerReadAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
    {
        if (mediaIndex < 0) throw new ArgumentOutOfRangeException(nameof(mediaIndex));
        Trace("viewer.read.begin", new { galleryId = post.Id, galleryUrl = post.FileUrl, mediaIndex });
        var cache = await EnsureViewerGalleryCacheAsync(post, mediaIndex, cancellationToken);
        if (mediaIndex >= cache.ImagePageUrls.Count)
            throw new InvalidDataException($"E-Hentai gallery has no image at index {mediaIndex + 1}.");
        Trace("viewer.read.image_page", new
        {
            galleryId = post.Id,
            mediaIndex,
            imagePageUrl = cache.ImagePageUrls[mediaIndex],
            discoveredImagePages = cache.ImagePageUrls.Count
        });
        return await OpenResolvedImageReadAsync(cache.ImagePageUrls[mediaIndex], cancellationToken);
    }

    private async Task<ViewerGalleryCache> EnsureViewerGalleryCacheAsync(
        GalleryPost post, int targetIndex, CancellationToken cancellationToken)
    {
        var key = post.FileUrl;
        var galleryGate = _viewerCacheGates.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await galleryGate.WaitAsync(cancellationToken);
        try
        {
            if (!_viewerGalleryCache.TryGetValue(key, out var cache))
            {
                var galleryUrl = ResolveSitePage(post.FileUrl).AbsoluteUri;
                Trace("viewer.gallery_cache.miss", new { galleryId = post.Id, galleryUrl, targetIndex });
                var html = await GetEHtmlAsync(galleryUrl, cancellationToken);
                var expectedCount = ParseExpectedImageCount(html);
                cache = new ViewerGalleryCache
                {
                    NextGalleryPageUrl = galleryUrl,
                    ExpectedCount = expectedCount
                };
                cache.VisitedGalleryPageUrls.Add(galleryUrl);
                AppendViewerImagePages(cache, html);
                cache.NextGalleryPageUrl = GetNextGalleryPageUrl(html, galleryUrl);
                // Publish only a fully parsed initial page. A malformed response must not
                // leave a half-initialized cache that turns the next attempt into a false loop.
                _viewerGalleryCache[key] = cache;
                Trace("viewer.gallery_cache.initialized", new
                {
                    galleryId = post.Id,
                    expectedCount = cache.ExpectedCount,
                    discoveredImagePages = cache.ImagePageUrls.Count,
                    nextPageUrl = cache.NextGalleryPageUrl
                });
            }
            else
            {
                Trace("viewer.gallery_cache.hit", new
                {
                    galleryId = post.Id,
                    targetIndex,
                    discoveredImagePages = cache.ImagePageUrls.Count,
                    nextPageUrl = cache.NextGalleryPageUrl
                });
            }

            while (cache.ImagePageUrls.Count <= targetIndex &&
                   !cache.IsComplete &&
                   cache.NextGalleryPageUrl is { } nextUrl)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Do not mark a page as visited until its request and parsing succeed.
                // A transient HTTP failure must leave the cursor retryable, as in the Rust provider.
                if (cache.VisitedGalleryPageUrls.Contains(nextUrl))
                {
                    Trace("viewer.gallery_page.repeated_cursor", new
                    {
                        galleryId = post.Id,
                        url = nextUrl,
                        discoveredImagePages = cache.ImagePageUrls.Count,
                        expectedCount = cache.ExpectedCount
                    });
                    throw new InvalidDataException(
                        $"E-Hentai gallery pagination returned a repeated page URL: {nextUrl}");
                }

                Trace("viewer.gallery_page.fetch", new { galleryId = post.Id, url = nextUrl });
                var html = await GetEHtmlAsync(nextUrl, cancellationToken);
                var previousCount = cache.ImagePageUrls.Count;
                AppendViewerImagePages(cache, html);
                var next = GetNextGalleryPageUrl(html, nextUrl);
                cache.VisitedGalleryPageUrls.Add(nextUrl);
                Trace("viewer.gallery_page.parsed", new
                {
                    galleryId = post.Id,
                    url = nextUrl,
                    addedImagePages = cache.ImagePageUrls.Count - previousCount,
                    totalImagePages = cache.ImagePageUrls.Count
                });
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
        finally { galleryGate.Release(); }
    }

    private void AppendViewerImagePages(ViewerGalleryCache cache, string html)
    {
        foreach (var url in ExtractImagePageUrls(html))
        {
            if (cache.ImagePageUrlSet.Add(url))
                cache.ImagePageUrls.Add(url);
        }
    }

    private string? GetNextGalleryPageUrl(string html, string? currentPageUrl = null) =>
        EHentaiHtmlParser.GetNextGalleryPageUrl(BaseUri, html, currentPageUrl);

    /// <summary>Opens an E-Hentai image page (/s/...) and returns the URL of the full image on it.</summary>
    private async Task<IReadOnlyList<Uri>> ResolveImageUrisAsync(string imagePageUrl, CancellationToken cancellationToken)
    {
        Trace("image.resolve.begin", new { imagePageUrl });
        var imageHtml = await GetEHtmlAsync(imagePageUrl, cancellationToken);
        var candidates = EHentaiHtmlParser.ExtractImageCandidates(imageHtml);
        var resolved = EHentaiHtmlParser.FilterImageCandidates(BaseUri, imagePageUrl, candidates);

        if (resolved.Count == 0)
        {
            Trace("image.resolve.failed", new { imagePageUrl, htmlCharacters = imageHtml.Length, rawCandidates = candidates });
            throw new InvalidDataException(
                $"E-Hentai did not expose a usable external image URL on {imagePageUrl}. " +
                "The image page may be showing a login, access, or hotlink challenge.");
        }
        Trace("image.resolve.complete", new
        {
            imagePageUrl,
            htmlCharacters = imageHtml.Length,
            rawCandidates = candidates,
            resolvedCandidates = resolved.Select(x => x.AbsoluteUri).ToArray()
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
                    imagePageUrl,
                    candidate = candidate.AbsoluteUri,
                    exception = ex.GetType().Name,
                    message = ex.Message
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
                IsValidImageFile(path));
        if (existing is not null) return existing;

        var galleryHtml = await GetEHtmlAsync(ResolveSitePage(post.FileUrl).AbsoluteUri, cancellationToken);
        var imagePageUrl = ExtractImagePageUrls(galleryHtml).FirstOrDefault();
        if (imagePageUrl is null)
            throw new InvalidDataException("E-Hentai gallery contains no accessible image pages.");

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

            if (!IsValidImageFile(temporary))
                throw new InvalidDataException("E-Hentai returned invalid image data for the single-image download.");

            File.Move(temporary, destination, overwrite: true);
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
        var expectedCount = ParseExpectedImageCount(pageHtml);
        Trace("archive.gallery_page.loaded", new { galleryId = post.Id, galleryUrl, expectedCount, htmlCharacters = pageHtml.Length });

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
            if (match.Success && int.TryParse(match.Groups["index"].Value, out var existingIndex) &&
                IsValidImageFile(existingPath))
            {
                existingImageIndices.Add(existingIndex);
            }
        }
        var lastCheckpointIndex = 0;

        async Task SaveCheckpointAsync(bool completed)
        {
            var manifest = System.Text.Json.JsonSerializer.Serialize(
                new EHentaiArchiveManifest(
                    SourceId, post.Id, galleryUrl, expectedCount, imageIndex, imageIndex,
                    completed, DateTimeOffset.UtcNow),
                InfrastructureJsonContext.CamelCaseIndented.EHentaiArchiveManifest);
            await File.WriteAllTextAsync(manifestTemp, manifest, cancellationToken);
            File.Move(manifestTemp, manifestPath, overwrite: true);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!seenGalleryPages.Add(galleryUrl))
                throw new InvalidDataException("E-Hentai gallery pagination returned a repeated page URL.");
            Trace("archive.gallery_page.processing", new { galleryId = post.Id, galleryUrl, imageIndex, discoveredPages = seenImagePages.Count });

            foreach (var imagePageUrl in ExtractImagePageUrls(pageHtml))
            {
                cancellationToken.ThrowIfCancellationRequested();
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

                if (!IsValidImageFile(temporary))
                    throw new InvalidDataException($"E-Hentai returned invalid image data at page {imageIndex}.");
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

            var nextUrl = GetNextGalleryPageUrl(pageHtml, galleryUrl);
            if (nextUrl is null) break;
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
            galleryId = post.Id,
            images = imageIndex,
            totalBytes,
            elapsedMs = archiveStarted.ElapsedMilliseconds,
            galleryDirectory
        });
        progress?.Report(new GalleryDownloadProgress(
            totalBytes, totalBytes,
            totalBytes / Math.Max(started.Elapsed.TotalSeconds, 0.001),
            SourceId, post.Id, true));
        return galleryDirectory;
    }
}

