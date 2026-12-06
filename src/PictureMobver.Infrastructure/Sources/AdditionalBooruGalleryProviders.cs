using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>Common HTTP and media handling for booru APIs with provider-specific JSON contracts.</summary>
public abstract class BooruGalleryProviderBase : IGalleryProgressSourceProvider, IResumableGalleryDownloadProvider, IDisposable
{
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    protected readonly Uri BaseUri;
    protected virtual void ConfigureRequest(HttpRequestMessage request) { }
    protected virtual ValueTask BeforeRequestAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    protected BooruGalleryProviderBase(string sourceId, string displayName, string baseUrl, HttpClient? client = null)
    {
        SourceId = sourceId;
        DisplayName = displayName;
        BaseUri = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        if (BaseUri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Gallery source must use HTTPS.", nameof(baseUrl));

        _ownsClient = client is null;
        _client = client ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            // Parallel download lanes need connections; per-source lane limits live in the UI layer.
            MaxConnectionsPerServer = 8,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2)
        })
        { Timeout = TimeSpan.FromSeconds(45) };
        if (_client.DefaultRequestHeaders.UserAgent.Count == 0)
            _client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "PictureMobver/0.2 (https://github.com/AlexanderRozov/PictureMobver)");
    }

    public string SourceId { get; }
    public string DisplayName { get; }
    public virtual bool SupportsResumableTransfer => true;

    public virtual string GetDownloadFileName(GalleryPost post)
    {
        var extension = post.FileExtension?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!extension.StartsWith(".", StringComparison.Ordinal)) extension = "." + extension;
        if (extension.Length is < 2 or > 12 || !extension[1..].All(char.IsAsciiLetterOrDigit))
            extension = ".jpg";
        var sampleSuffix = post.IsSample ? GalleryFileNaming.SampleSuffix : string.Empty;
        return $"{SourceId}_{post.Id}{sampleSuffix}{extension}";
    }

    public virtual async Task<GalleryMediaResponse> OpenDownloadAsync(
        Uri mediaUri, long offset, string? entityTag, DateTimeOffset? lastModified,
        CancellationToken cancellationToken = default)
    {
        if (!mediaUri.IsAbsoluteUri || mediaUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only HTTPS media URLs are allowed.");
        await BeforeRequestAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        if (offset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(offset, null);
            if (!string.IsNullOrWhiteSpace(entityTag) &&
                !entityTag.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
                request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(entityTag));
            else if (lastModified.HasValue)
                request.Headers.IfRange = new RangeConditionHeaderValue(lastModified.Value);
        }
        ConfigureRequest(request);
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (response.IsSuccessStatusCode && mediaType is not null &&
                (mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) ||
                 mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase) ||
                 mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
                 mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Media host '{mediaUri.Host}' returned {mediaType} instead of an image.");

            return new GalleryMediaResponse(stream, (int)response.StatusCode,
                response.Content.Headers.ContentLength,
                response.Content.Headers.ContentRange?.From,
                response.Content.Headers.ContentRange?.Length,
                response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified,
                () => { response.Dispose(); return ValueTask.CompletedTask; });
        }
        catch { response.Dispose(); throw; }
    }

    public virtual Task<string> DownloadResumableAsync(
        GalleryPost post, string destinationDirectory, IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        new ResumableMediaTransferService().DownloadAsync(this, post, destinationDirectory, progress, cancellationToken);

    public abstract Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default);
    public abstract Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default);

    protected async Task<JsonDocument> GetJsonAsync(string relativeUrl, CancellationToken cancellationToken)
    {
        await BeforeRequestAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUri, relativeUrl));
        ConfigureRequest(request);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    protected async Task<string> GetTextAsync(string relativeUrl, CancellationToken cancellationToken)
    {
        await BeforeRequestAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUri, relativeUrl));
        ConfigureRequest(request);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    protected Uri? ResolveMedia(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Uri.TryCreate(BaseUri, value, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        return uri;
    }

    protected GalleryPost? CreatePost(long? id, string? fileUrl, string? previewUrl,
        IReadOnlyList<string> tags, int? width, int? height, long? size, string? rating, string? extension)
    {
        var file = ResolveMedia(fileUrl);
        if (id is null || file is null) return null;
        var preview = ResolveMedia(previewUrl) ?? file;
        // Some Moebooru responses expose file_ext as "jpg" without the leading dot.
        // Path.Combine would then produce names such as "yandere_123jpg".
        var ext = (string.IsNullOrWhiteSpace(extension) ? Path.GetExtension(file.AbsolutePath) : extension)
            .Trim().ToLowerInvariant();
        if (!ext.StartsWith(".", StringComparison.Ordinal))
            ext = "." + ext;
        if (ext.Length is < 2 or > 12 || !ext[1..].All(char.IsAsciiLetterOrDigit))
            ext = Path.GetExtension(file.AbsolutePath).ToLowerInvariant();
        if (ext.Length is < 2 or > 12 || !ext[1..].All(char.IsAsciiLetterOrDigit))
            ext = ".jpg";
        return new GalleryPost(SourceId, id.Value, preview.AbsoluteUri, file.AbsoluteUri,
            tags, width, height, size, rating, ext);
    }

    public virtual Task<IReadOnlyList<Uri>> ResolveOriginalMediaUrlsAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<Uri>>(Array.Empty<Uri>());
    }

    public virtual async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        if (!mediaUri.IsAbsoluteUri || mediaUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only HTTPS media URLs are allowed.");
        await BeforeRequestAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        ConfigureRequest(request);
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            response.EnsureSuccessStatusCode();
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null &&
                (mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) ||
                 mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase) ||
                 mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
                 mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException(
                    $"Media host '{mediaUri.Host}' returned {mediaType} instead of an image. " +
                    "The site may be showing a hotlink challenge, login page, or access error.");
            }
            return new OwnedResponseStream(await response.Content.ReadAsStreamAsync(cancellationToken), response);
        }
        catch { response.Dispose(); throw; }
    }

    public virtual Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        DownloadWithProgressAsync(post, destinationDirectory, null, cancellationToken);

    public virtual async Task<string> DownloadWithProgressAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var extension = post.FileExtension?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!extension.StartsWith(".", StringComparison.Ordinal)) extension = "." + extension;
        if (extension.Length is < 2 or > 12 || !extension[1..].All(char.IsAsciiLetterOrDigit))
            extension = ".jpg";
        var sampleSuffix = post.IsSample ? GalleryFileNaming.SampleSuffix : string.Empty;
        var destination = Path.Combine(destinationDirectory, $"{SourceId}_{post.Id}{sampleSuffix}{extension}");
        if (File.Exists(destination)) return destination;
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        var started = System.Diagnostics.Stopwatch.StartNew();
        long received = 0;
        long lastReportMs = 0;
        try
        {
            await using var source = await OpenReadAsync(new Uri(post.FileUrl), cancellationToken);
            await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[128 * 1024];
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                    // At most ~10 reports per second: every 128 KB chunk would flood the UI thread.
                    if (progress is not null && started.ElapsedMilliseconds - lastReportMs >= 100)
                    {
                        lastReportMs = started.ElapsedMilliseconds;
                        progress.Report(new GalleryDownloadProgress(received, post.FileSize,
                            received / Math.Max(started.Elapsed.TotalSeconds, 0.001), SourceId, post.Id));
                    }
                }
                await target.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (received == 0)
                throw new InvalidDataException($"Media host '{new Uri(post.FileUrl).Host}' returned an empty image response.");
            // A short file is a truncated download: never keep it as if it were the original.
            if (!post.IsSample && post.FileSize is > 0 && received < post.FileSize)
                throw new InvalidDataException($"Incomplete download: received {received:N0} of {post.FileSize:N0} bytes.");
            if (File.Exists(destination)) File.Delete(temp);
            else File.Move(temp, destination);
            progress?.Report(new GalleryDownloadProgress(received, post.FileSize ?? received, received / Math.Max(started.Elapsed.TotalSeconds, 0.001), SourceId, post.Id, true));
            return destination;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    protected static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    protected static long? Number(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out n)) return n;
        return null;
    }

    protected static IReadOnlyList<string> SplitTags(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public void Dispose() { if (_ownsClient) _client.Dispose(); }

    private sealed class OwnedResponseStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); response.Dispose(); } base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); response.Dispose(); GC.SuppressFinalize(this); }
    }
}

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

/// <summary>Rule34.xxx uses the same Gelbooru 0.2 DAPI contract.</summary>
public sealed class Rule34GalleryProvider(HttpClient? client = null)
    : GelbooruGalleryProvider("rule34", "Rule34.xxx", "https://api.rule34.xxx", client)
{
    public string? ApiKey { get; private set; }
    public string? UserId { get; private set; }
    public bool HasCredentials => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(UserId);

    public void SetCredentials(string? apiKey, string? userId)
    {
        ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        UserId = string.IsNullOrWhiteSpace(userId) ? null : userId.Trim();
    }

    protected override string AddApiCredentials(string relativeUrl)
    {
        if (!HasCredentials)
            throw new InvalidOperationException("Rule34 requires an API key and user ID. Configure them in Gallery settings.");
        var separator = relativeUrl.Contains("?", StringComparison.Ordinal) ? "&" : "?";
        return relativeUrl + separator + "api_key=" + Uri.EscapeDataString(ApiKey!) +
            "&user_id=" + Uri.EscapeDataString(UserId!);
    }

    public override async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        if (!HasCredentials)
            throw new InvalidOperationException("Rule34 API credentials are missing. Open Gallery settings and enter your API key and user ID.");

        try
        {
            return await base.SearchAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new HttpRequestException(
                $"Rule34 rejected the API credentials (HTTP {(int)ex.StatusCode!.Value}). Verify the API key and user ID in Gallery → Source settings.",
                ex, ex.StatusCode);
        }
    }

    public override Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        if (!HasCredentials) return Task.FromResult<IReadOnlyList<string>>([]);
        return base.SuggestTagsAsync(prefix, cancellationToken);
    }

    protected override string HtmlSearchBaseUrl => "https://rule34.xxx/";
    protected override bool AllowHtmlFallbackForAuthentication => false;

    protected override void ConfigureRequest(HttpRequestMessage request)
    {
        request.Headers.Referrer = new Uri("https://rule34.xxx/");
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124.0.0.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/xml, */*;q=0.8");
    }
}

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


/// <summary>
/// E-Hentai HTML gallery provider. Search results represent galleries; downloading a queued
/// gallery enumerates its image pages and stores every image in a dedicated subdirectory.
/// Login-only ExHentai galleries are not supported by this public provider.
/// </summary>
public sealed class EHentaiGalleryProvider(HttpClient? client = null)
    : BooruGalleryProviderBase("e-hentai", "E-Hentai", "https://e-hentai.org", client), IGallerySingleImageProvider
{
    private readonly Dictionary<string, Dictionary<int, string>> _searchPageUrls = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private long _lastRequestTimestamp;

    public override bool SupportsResumableTransfer => false;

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
        var searchParts = (request.Tags ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var category = searchParts.FirstOrDefault(x => x.StartsWith("cats:", StringComparison.OrdinalIgnoreCase))?[5..] ?? "0";
        var search = string.Join(' ', searchParts.Where(x => !x.StartsWith("cats:", StringComparison.OrdinalIgnoreCase)));
        var query = Uri.EscapeDataString(search);
        var searchKey = $"{category}|{search}";
        var firstUrl = $"/?f_cats={Uri.EscapeDataString(category)}&f_search={query}";
        if (!_searchPageUrls.TryGetValue(searchKey, out var pageUrls))
            _searchPageUrls[searchKey] = pageUrls = new Dictionary<int, string> { [1] = firstUrl };

        var html = string.Empty;
        var currentUrl = firstUrl;
        for (var currentPage = 1; currentPage <= page; currentPage++)
        {
            if (pageUrls.TryGetValue(currentPage, out var cachedUrl))
                currentUrl = cachedUrl;

            html = await GetTextAsync(currentUrl, cancellationToken);
            if (currentPage == page)
                break;

            var next = System.Text.RegularExpressions.Regex.Match(
                html,
                @"<a\b[^>]*\bid=""unext""[^>]*\bhref=""(?<url>[^""]+)""",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            if (!next.Success)
                return new GallerySearchPage([], page, false);

            currentUrl = ResolveSitePage(System.Net.WebUtility.HtmlDecode(next.Groups["url"].Value)).AbsoluteUri;
            pageUrls[currentPage + 1] = currentUrl;
        }

        var results = new List<GalleryPost>();
        const string galleryLinkPattern = @"href=""(?<url>(?:(?:https?:)?//[^""]+)?/g/(?<id>\d+)/(?<token>[^/""]+)/?)[^""]*""";

        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
            html,
            galleryLinkPattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (!long.TryParse(match.Groups["id"].Value, out var id))
                continue;

            var rowStart = html.LastIndexOf("<tr", match.Index, StringComparison.OrdinalIgnoreCase);
            var rowEnd = html.IndexOf("</tr>", match.Index, StringComparison.OrdinalIgnoreCase);
            var row = rowStart >= 0 && rowEnd > rowStart
                ? html.Substring(rowStart, rowEnd + 5 - rowStart)
                : match.Value;

            var galleryUrl = ResolveSitePage(System.Net.WebUtility.HtmlDecode(match.Groups["url"].Value)).AbsoluteUri;
            var titleMatch = System.Text.RegularExpressions.Regex.Match(
                row,
                @"<[^>]*class=""[^""]*\bglink\b[^""]*""[^>]*>(?<title>.*?)</[^>]+>",
                System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            var title = System.Net.WebUtility.HtmlDecode(
                System.Text.RegularExpressions.Regex.Replace(titleMatch.Groups["title"].Value, @"<.*?>", string.Empty)).Trim();
            if (string.IsNullOrWhiteSpace(title))
                title = $"Gallery {id}";

            // Lazy-loaded listings keep the real URL in data-src and a placeholder (blank.gif or a data: URI)
            // in src. Prefer data-src, skip placeholders, resolve protocol-relative "//ehgt.org/..." URLs.
            string? preview = null;
            var imageTag = System.Text.RegularExpressions.Regex.Match(
                row, @"<img\b[^>]*>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
            if (imageTag.Success)
            {
                foreach (var attribute in new[] { "data-src", "src" })
                {
                    var attributeMatch = System.Text.RegularExpressions.Regex.Match(
                        imageTag.Value,
                        $@"(?<![\w-]){attribute}\s*=\s*[""'](?<url>[^""']+)[""']",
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

        var hasNextPage = System.Text.RegularExpressions.Regex.IsMatch(
            html,
            @"<a\b[^>]*\bid=""unext""[^>]*\bhref=""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        return new GallerySearchPage(
            results.Take(Math.Clamp(request.PageSize, 1, 100)).ToArray(),
            page,
            hasNextPage);
    }

    public override Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Opens an E-Hentai image page (/s/...) and returns the URL of the full image on it.</summary>
    private async Task<Uri> ResolveImageUriAsync(string imagePageUrl, CancellationToken cancellationToken)
    {
        var imageHtml = await GetTextAsync(imagePageUrl, cancellationToken);
        var sourceMatch = System.Text.RegularExpressions.Regex.Match(imageHtml,
            "<img[^>]+id=\"img\"[^>]+src=\"(?<url>[^\"]+)\"|<img[^>]+src=\"(?<url2>[^\"]+)\"[^>]+id=\"img\"",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var imageUrl = sourceMatch.Groups["url"].Success ? sourceMatch.Groups["url"].Value : sourceMatch.Groups["url2"].Value;
        if (string.IsNullOrWhiteSpace(imageUrl))
            throw new InvalidDataException($"E-Hentai image URL was not found for {imagePageUrl}");
        return new Uri(System.Net.WebUtility.HtmlDecode(imageUrl), UriKind.Absolute);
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
            .FirstOrDefault(path => !path.EndsWith(".part", StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;

        var galleryHtml = await GetTextAsync(ResolveSitePage(post.FileUrl).AbsoluteUri, cancellationToken);
        var firstImagePage = System.Text.RegularExpressions.Regex.Match(
            galleryHtml, "href=\"(?<url>(?:(?:https?:)?//[^\"]+)?/s/[^\"]+)\"",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!firstImagePage.Success)
            throw new InvalidDataException("E-Hentai gallery contains no accessible image pages.");

        var imageUri = await ResolveImageUriAsync(
            ResolveSitePage(System.Net.WebUtility.HtmlDecode(firstImagePage.Groups["url"].Value)).AbsoluteUri,
            cancellationToken);
        var extension = Path.GetExtension(imageUri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 8) extension = ".jpg";
        var destination = Path.Combine(destinationDirectory, $"e-hentai_{post.Id}{extension}");

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using var source = await OpenReadAsync(imageUri, cancellationToken);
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
        var galleryDirectory = Path.Combine(destinationDirectory, $"e-hentai_{post.Id}");
        Directory.CreateDirectory(galleryDirectory);
        var galleryUrl = ResolveSitePage(post.FileUrl).AbsoluteUri;
        var firstPage = await GetTextAsync(galleryUrl, cancellationToken);
        var countMatch = System.Text.RegularExpressions.Regex.Match(firstPage, @">(?<count>[0-9,]+) pages?</", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var expectedCount = int.TryParse(countMatch.Groups["count"].Value.Replace(",", string.Empty), out var count) ? count : int.MaxValue;

        var imagePageUrls = new List<string>();
        for (var galleryPage = 0; galleryPage < 1000 && imagePageUrls.Count < expectedCount; galleryPage++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageHtml = galleryPage == 0 ? firstPage : await GetTextAsync($"{galleryUrl.TrimEnd('/')}/?p={galleryPage}", cancellationToken);
            var previousCount = imagePageUrls.Count;
            foreach (System.Text.RegularExpressions.Match link in System.Text.RegularExpressions.Regex.Matches(
                pageHtml, "href=\"(?<url>(?:(?:https?:)?//[^\"]+)?/s/[^\"]+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                var url = ResolveSitePage(System.Net.WebUtility.HtmlDecode(link.Groups["url"].Value)).AbsoluteUri;
                if (!imagePageUrls.Contains(url, StringComparer.OrdinalIgnoreCase)) imagePageUrls.Add(url);
            }
            if (imagePageUrls.Count >= expectedCount || imagePageUrls.Count == previousCount) break;
        }

        if (imagePageUrls.Count == 0)
            throw new InvalidDataException("E-Hentai gallery contains no accessible image pages.");

        long totalBytes = 0;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var downloaded = 0;
        foreach (var imagePageUrl in imagePageUrls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = await ResolveImageUriAsync(imagePageUrl, cancellationToken);
            var extension = Path.GetExtension(uri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(extension) || extension.Length > 8) extension = ".jpg";
            var destination = Path.Combine(galleryDirectory, $"{downloaded + 1:0000}{extension}");
            if (!File.Exists(destination))
            {
                var temporary = destination + ".part";
                try
                {
                    await using var source = await OpenReadAsync(uri, cancellationToken);
                    await using (var target = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous))
                    {
                        var buffer = new byte[128 * 1024];
                        int read;
                        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                        {
                            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            totalBytes += read;
                            progress?.Report(new GalleryDownloadProgress(totalBytes, null,
                                totalBytes / Math.Max(started.Elapsed.TotalSeconds, 0.001), SourceId, post.Id));
                        }
                    }
                    File.Move(temporary, destination, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            downloaded++;
        }

        progress?.Report(new GalleryDownloadProgress(totalBytes, totalBytes,
            totalBytes / Math.Max(started.Elapsed.TotalSeconds, 0.001), SourceId, post.Id, true));
        return galleryDirectory;
    }
}
