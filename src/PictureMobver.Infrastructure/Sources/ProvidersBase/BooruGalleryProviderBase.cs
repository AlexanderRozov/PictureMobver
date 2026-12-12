using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources.ProvidersBase;

/// <summary>Common HTTP and media handling for booru APIs with provider-specific JSON contracts.</summary>
public abstract class BooruGalleryProviderBase : IGalleryProgressSourceProvider, IViewerMediaProvider, IDisposable
{
    private readonly HttpClient _client;
    private readonly ILogger<BooruGalleryProviderBase> _logger = PictureMobverLogging.CreateLogger<BooruGalleryProviderBase>();
    private readonly bool _ownsClient;
    protected readonly Uri BaseUri;
    protected virtual void ConfigureRequest(HttpRequestMessage request) { }
    protected virtual ValueTask BeforeRequestAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    private async Task<HttpResponseMessage> SendWithDiagnosticsAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var host = request.RequestUri?.Host ?? "unknown";
        _logger.LogDebug("HTTP request started. Source={SourceId} Method={Method} Host={Host}",
            SourceId, request.Method.Method, host);
        try
        {
            var response = await _client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (response.IsSuccessStatusCode)
                _logger.LogDebug("HTTP response received. Source={SourceId} Method={Method} Host={Host} Status={StatusCode} Bytes={ContentLength} ElapsedMs={ElapsedMs:F0}",
                    SourceId, request.Method.Method, host, (int)response.StatusCode,
                    response.Content.Headers.ContentLength, elapsedMs);
            else
                _logger.LogWarning("HTTP response failed. Source={SourceId} Method={Method} Host={Host} Status={StatusCode} ElapsedMs={ElapsedMs:F0}",
                    SourceId, request.Method.Method, host, (int)response.StatusCode, elapsedMs);
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("HTTP request cancelled. Source={SourceId} Method={Method} Host={Host}",
                SourceId, request.Method.Method, host);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "HTTP request failed. Source={SourceId} Method={Method} Host={Host}",
                SourceId, request.Method.Method, host);
            throw;
        }
    }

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
    public virtual ProviderCapabilities Capabilities => ProviderCapabilities.Legacy with
    {
        SupportsResumableDownloads = true
    };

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
        var response = await SendWithDiagnosticsAsync(request, cancellationToken);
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
        using var response = await SendWithDiagnosticsAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    protected async Task<string> GetTextAsync(string relativeUrl, CancellationToken cancellationToken)
    {
        await BeforeRequestAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUri, relativeUrl));
        ConfigureRequest(request);
        using var response = await SendWithDiagnosticsAsync(request, cancellationToken);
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

    public virtual Task<int?> GetViewerMediaCountAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<int?>(1);
    }

    public virtual Task<Stream> OpenViewerReadAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        if (mediaIndex != 0)
            throw new ArgumentOutOfRangeException(nameof(mediaIndex),
                "This gallery source exposes exactly one viewer image per post.");
        return OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
    }

    public virtual async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        if (!mediaUri.IsAbsoluteUri || mediaUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only HTTPS media URLs are allowed.");
        await BeforeRequestAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        ConfigureRequest(request);
        var response = await SendWithDiagnosticsAsync(request, cancellationToken);
        try
        {
            response.EnsureSuccessStatusCode();
            MediaResponseValidator.EnsureImageContentType(
                response.Content.Headers.ContentType?.MediaType, mediaUri.Host);
            return new ResponseOwnedStream(await response.Content.ReadAsStreamAsync(cancellationToken), response);
        }
        catch { response.Dispose(); throw; }
    }

    /// <summary>Reads a protected media URL using the page that embeds it as the HTTP referrer.</summary>
    protected async Task<Stream> OpenReadWithRefererAsync(
        Uri mediaUri, Uri referer, CancellationToken cancellationToken = default)
    {
        if (!mediaUri.IsAbsoluteUri || mediaUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only HTTPS media URLs are allowed.");
        if (!referer.IsAbsoluteUri || referer.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only HTTPS referrer URLs are allowed.");

        await BeforeRequestAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        ConfigureRequest(request);
        // Provider configuration may set an HTML Accept header for gallery pages.
        // Replace it for media requests so protected image hosts receive an image-specific Accept.
        request.Headers.Accept.Clear();
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        request.Headers.Referrer = referer;
        var response = await SendWithDiagnosticsAsync(request, cancellationToken);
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
            return new ResponseOwnedStream(await response.Content.ReadAsStreamAsync(cancellationToken), response);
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

    /// <summary>Distinct, non-empty "name" values of a JSON tag array, capped for autocomplete lists.</summary>
    protected static IReadOnlyList<string> ReadTagNames(JsonElement tagArray, int limit = 12) =>
        tagArray.EnumerateArray()
            .Select(x => String(x, "name"))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToArray()!;

    public void Dispose() { if (_ownsClient) _client.Dispose(); }
}
