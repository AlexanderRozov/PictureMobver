using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// Danbooru API adapter. The public API search is limited to two tag terms;
/// remaining terms are applied locally, following the post-filter approach used by Grabber.
/// Search pages are cached so navigating forward/backward does not repeat API calls.
/// </summary>
public sealed class DanbooruGalleryProvider : IGalleryProgressSourceProvider, IResumableGalleryDownloadProvider, IDisposable
{
    private const int ApiPageSize = 200;
    // Unauthenticated and Member accounts are limited to 1,000 search pages by Danbooru.
    // At 200 posts per page, the maximum raw result window is 200,000 posts.
    private const int MaximumSourcePagesPerQuery = 1_000;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly Uri _baseUri;
    private readonly SemaphoreSlim _searchGate = new(1, 1);
    private readonly Dictionary<string, SearchState> _searchCache = new(StringComparer.OrdinalIgnoreCase);

    public DanbooruGalleryProvider(HttpClient? httpClient = null, string baseUrl = "https://danbooru.donmai.us")
    {
        _baseUri = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        if (_baseUri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Gallery source must use HTTPS.", nameof(baseUrl));

        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 12,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2)
        })
        { Timeout = TimeSpan.FromSeconds(30) };

        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PictureMobver/0.2 (gallery browser)");
    }

    public string SourceId => "danbooru";
    public string DisplayName => "Danbooru";
    public bool SupportsResumableTransfer => true;

    public string GetDownloadFileName(GalleryPost post) =>
        $"danbooru_{post.Id}{NormalizeExtension(post.FileExtension)}";

    public async Task<GalleryMediaResponse> OpenDownloadAsync(
        Uri mediaUri, long offset, string? entityTag, DateTimeOffset? lastModified,
        CancellationToken cancellationToken = default)
    {
        if (!mediaUri.IsAbsoluteUri || mediaUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only HTTPS media URLs are allowed.");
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
        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
                MediaResponseValidator.EnsureImageContentType(
                    response.Content.Headers.ContentType?.MediaType, mediaUri.Host);

            return new GalleryMediaResponse(stream, (int)response.StatusCode,
                response.Content.Headers.ContentLength,
                response.Content.Headers.ContentRange?.From,
                response.Content.Headers.ContentRange?.Length,
                response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified,
                () => { response.Dispose(); return ValueTask.CompletedTask; },
                response.Headers.RetryAfter?.Delta,
                response.Headers.RetryAfter?.Date);
        }
        catch { response.Dispose(); throw; }
    }

    public Task<string> DownloadResumableAsync(
        GalleryPost post, string destinationDirectory, IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        new ResumableMediaTransferService().DownloadAsync(this, post, destinationDirectory, progress, cancellationToken);

    public async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var requestedPage = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);
        var parsed = ParsedQuery.Parse(request.Tags ?? string.Empty);
        var cacheKey = parsed.NormalizedQuery;

        await _searchGate.WaitAsync(cancellationToken);
        try
        {
            if (!_searchCache.TryGetValue(cacheKey, out var state))
            {
                if (_searchCache.Count >= 12)
                    _searchCache.Remove(_searchCache.Keys.First());
                state = new SearchState(parsed.SourceQuery);
                state.CountTask = FetchPostCountAsync(parsed.SourceQuery, cancellationToken);
                _searchCache[cacheKey] = state;
            }

            var requiredCount = (long)requestedPage * pageSize;
            while (!state.Exhausted && state.Posts.Count < requiredCount &&
                   state.NextSourcePage <= MaximumSourcePagesPerQuery)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourcePage = await FetchSourcePageAsync(state.SourceQuery, state.NextSourcePage, cancellationToken);
                state.NextSourcePage++;

                foreach (var post in sourcePage.Posts)
                {
                    if (parsed.Matches(post))
                        state.Posts.Add(post);
                }

                // Exhaustion is determined by the raw API array length, not by how many
                // records could be converted into gallery models.
                if (sourcePage.RawCount < ApiPageSize || sourcePage.RawCount == 0)
                    state.Exhausted = true;
            }

            var skip = checked((requestedPage - 1) * pageSize);
            var posts = state.Posts.Skip(skip).Take(pageSize).ToArray();
            var hasMore = state.Posts.Count > skip + posts.Length ||
                          (!state.Exhausted && state.NextSourcePage <= MaximumSourcePagesPerQuery);

            long? totalCount = null;
            if (state.CountTask is { } countTask)
            {
                try { totalCount = await countTask.WaitAsync(TimeSpan.FromMilliseconds(900), cancellationToken); }
                catch (TimeoutException) { }
                catch (HttpRequestException) { }
                catch (JsonException) { }
            }

            var totalCountIsExact = string.Equals(
                parsed.SourceQuery, parsed.NormalizedQuery, StringComparison.OrdinalIgnoreCase);
            var maximumReachablePosts = (long)MaximumSourcePagesPerQuery * ApiPageSize;
            var totalPages = totalCount.HasValue
                ? Math.Max(1, (int)Math.Ceiling(Math.Min(totalCount.Value, maximumReachablePosts) / (double)pageSize))
                : (int?)null;
            return new GallerySearchPage(posts, requestedPage, hasMore, totalCount, totalCountIsExact, totalPages);
        }
        finally
        {
            _searchGate.Release();
        }
    }

    private async Task<long?> FetchPostCountAsync(string sourceQuery, CancellationToken cancellationToken)
    {
        try
        {
            var query = $"counts/posts.json?tags={Uri.EscapeDataString(sourceQuery)}";
            using var response = await _httpClient.GetAsync(new Uri(_baseUri, query),
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            if (document.RootElement.TryGetProperty("counts", out var counts) &&
                counts.TryGetProperty("posts", out var posts) && posts.TryGetInt64(out var total))
                return total;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (HttpRequestException) { }
        catch (JsonException) { }
        return null;
    }

    private async Task<SourcePageResult> FetchSourcePageAsync(
        string sourceQuery, int sourcePage, CancellationToken cancellationToken)
    {
        var query = $"posts.json?limit={ApiPageSize}&page={sourcePage}&tags={Uri.EscapeDataString(sourceQuery)}";
        using var response = await _httpClient.GetAsync(
            new Uri(_baseUri, query), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Danbooru returned an unexpected posts response.");

        var rawCount = document.RootElement.GetArrayLength();
        var posts = new List<GalleryPost>(rawCount);
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var post = ParsePost(element);
            if (post is not null) posts.Add(post);
        }

        return new SourcePageResult(posts, rawCount);
    }

    public async Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2) return [];
        var query = $"tags.json?limit=12&search[name_matches]={Uri.EscapeDataString(prefix + "*")}&search[order]=count";
        using var response = await _httpClient.GetAsync(new Uri(_baseUri, query), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array) return [];

        return document.RootElement.EnumerateArray()
            .Select(x => GetString(x, "name"))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray()!;
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            await EnsureSuccessAsync(response, cancellationToken);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new OwnedResponseStream(stream, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        DownloadWithProgressAsync(post, destinationDirectory, null, cancellationToken);

    public async Task<string> DownloadWithProgressAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var extension = NormalizeExtension(post.FileExtension);
        var safeName = $"danbooru_{post.Id}{extension}";
        var destination = Path.Combine(destinationDirectory, safeName);
        if (File.Exists(destination)) return destination;

        if (!Uri.TryCreate(post.FileUrl, UriKind.Absolute, out var mediaUri) ||
            mediaUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException($"Danbooru post #{post.Id} has no downloadable media URL.");

        var tempPath = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        var started = System.Diagnostics.Stopwatch.StartNew();
        long received = 0;
        long lastReportMs = 0;
        try
        {
            await using var source = await OpenReadAsync(mediaUri, cancellationToken);
            await using (var target = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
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
                            received / Math.Max(started.Elapsed.TotalSeconds, 0.001), "danbooru", post.Id));
                    }
                }
                await target.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (received == 0)
                throw new InvalidDataException("Danbooru returned an empty image response.");
            // A short file is a truncated download: never keep it as if it were the original.
            if (post.FileSize is > 0 && received < post.FileSize)
                throw new InvalidDataException($"Incomplete download: received {received:N0} of {post.FileSize:N0} bytes.");

            if (File.Exists(destination))
            {
                File.Delete(tempPath);
                return destination;
            }
            File.Move(tempPath, destination);
            progress?.Report(new GalleryDownloadProgress(received, post.FileSize ?? received,
                received / Math.Max(started.Elapsed.TotalSeconds, 0.001), "danbooru", post.Id, true));
            return destination;
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private GalleryPost? ParsePost(JsonElement element)
    {
        var id = GetInt64(element, "id");
        if (id is null) return null;

        // A Danbooru post is still a gallery result when its original file is unavailable.
        // Keep the post metadata and use the preview/large URL as a reduced-quality fallback.
        var originalValue = GetString(element, "file_url");
        var previewValue = GetString(element, "preview_file_url") ??
                           GetString(element, "large_file_url") ??
                           originalValue;
        var originalUrl = string.IsNullOrWhiteSpace(originalValue) ? null : ResolveMediaUrl(originalValue);
        var previewUrl = string.IsNullOrWhiteSpace(previewValue) ? null : ResolveMediaUrl(previewValue);
        var mediaUrl = originalUrl ?? previewUrl;
        var tags = GetString(element, "tag_string")?
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        var extensionSource = mediaUrl?.AbsolutePath ?? string.Empty;
        var extension = Path.GetExtension(extensionSource);
        if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";

        return new GalleryPost(
            SourceId,
            id.Value,
            previewUrl?.AbsoluteUri ?? mediaUrl?.AbsoluteUri ?? string.Empty,
            mediaUrl?.AbsoluteUri ?? string.Empty,
            tags,
            GetInt32(element, "image_width"),
            GetInt32(element, "image_height"),
            GetInt64(element, "file_size"),
            GetString(element, "rating"),
            NormalizeExtension(extension))
        {
            IsSample = originalUrl is null && previewUrl is not null,
            SampleUrl = originalUrl is null ? null : previewUrl?.AbsoluteUri
        };
    }

    private Uri? ResolveMediaUrl(string value)
    {
        if (!Uri.TryCreate(_baseUri, value, out var uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps ? uri : null;
    }

    private static void ValidateMediaUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only HTTPS media URLs are allowed.");
    }

    private static string NormalizeExtension(string? extension)
    {
        var normalized = (extension ?? ".jpg").ToLowerInvariant();
        return normalized is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".avif" ? normalized : ".jpg";
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? GetInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;

    private static int? GetInt32(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = response.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => "The gallery rate limit was reached. Wait and retry.",
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The gallery requires authentication or denied this request.",
            HttpStatusCode.NotFound => "The requested gallery resource was not found.",
            _ => $"Gallery request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase})."
        };
        throw new HttpRequestException(detail, null, response.StatusCode);
    }

    public void Dispose()
    {
        if (_ownsClient) _httpClient.Dispose();
        _searchGate.Dispose();
    }

    private sealed class ResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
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
