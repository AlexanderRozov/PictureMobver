using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Diagnostics;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>Wallhaven REST API adapter. It deliberately does not inherit Booru parsing behavior.</summary>
public sealed class WallhavenGalleryProvider : IResumableGalleryDownloadProvider, IViewerMediaProvider, IDisposable
{
    private static readonly HashSet<string> AllowedSorts =
        new(StringComparer.OrdinalIgnoreCase) { "date_added", "relevance", "random", "views", "favorites", "toplist" };
    private static readonly HashSet<string> AllowedTopRanges =
        new(StringComparer.OrdinalIgnoreCase) { "1d", "3d", "1w", "1M", "3M", "6M", "1y" };

    private readonly HttpClient _httpClient;
    private readonly ILogger<WallhavenGalleryProvider> _logger = PictureMobverLogging.CreateLogger<WallhavenGalleryProvider>();
    private readonly bool _ownsClient;
    private readonly Uri _baseUri;
    private readonly string? _apiKey;
    private readonly TimeSpan _minimumRequestInterval;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private readonly SemaphoreSlim _randomSeedGate = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _randomSeeds = new(StringComparer.Ordinal);
    private long _lastRequestTimestamp;
    private bool _disposed;

    public WallhavenGalleryProvider(
        HttpClient? httpClient = null,
        string? apiKey = null,
        TimeSpan? minimumRequestInterval = null,
        string baseUrl = "https://wallhaven.cc")
    {
        _baseUri = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        if (_baseUri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Wallhaven API must use HTTPS.", nameof(baseUrl));

        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _minimumRequestInterval = minimumRequestInterval ?? TimeSpan.FromMilliseconds(1400);
        if (_minimumRequestInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(minimumRequestInterval));

        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 4,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2)
        }) { Timeout = TimeSpan.FromSeconds(30) };

        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PictureMobver/0.2 (Wallhaven gallery provider)");
    }

    public string SourceId => "wallhaven";
    public string DisplayName => "Wallhaven";
    public ProviderCapabilities Capabilities => new(
        SupportsSearch: true,
        SupportsTagSuggestions: false,
        SupportsPagination: true,
        SupportsAuthentication: true,
        SupportsCollections: false,
        SupportsMultipleMedia: false,
        SupportsResumableDownloads: true,
        SupportsOriginalMedia: true,
        SupportedFilters: ["category", "rating", "purity", "sort", "sorting", "order", "toprange", "toplist_range", "atleast", "resolution", "resolutions", "ratio", "ratios", "color", "colors", "seed"]);
    public bool SupportsResumableTransfer => true;

    public async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var pageNumber = Math.Max(1, request.Page);
        var parsed = WallhavenQuery.Parse(request.ToQueryText());
        if (parsed.RequiresApiKey && _apiKey is null)
            throw new InvalidOperationException(
                "Wallhaven requires an API key for sketchy/NSFW searches. Configure a key before changing the purity filter.");

        if (parsed.Sorting.Equals("random", StringComparison.OrdinalIgnoreCase) &&
            parsed.Seed is null && pageNumber > 1)
        {
            var seedKey = GetRandomSeedKey(parsed);
            if (!_randomSeeds.TryGetValue(seedKey, out var seed))
            {
                await _randomSeedGate.WaitAsync(cancellationToken);
                try
                {
                    if (!_randomSeeds.TryGetValue(seedKey, out seed))
                    {
                        seed = await FetchRandomSeedAsync(parsed, cancellationToken);
                        if (string.IsNullOrWhiteSpace(seed))
                            throw new InvalidDataException("Wallhaven did not return a seed for random pagination.");
                        _randomSeeds[seedKey] = seed;
                    }
                }
                finally
                {
                    _randomSeedGate.Release();
                }
            }
            parsed = parsed with { Seed = seed };
        }

        var query = BuildSearchQuery(parsed, pageNumber);
        _logger.LogDebug("Wallhaven search started. Page={Page} QueryLength={QueryLength}", pageNumber, parsed.SearchText.Length);
        using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, "api/v1/search?" + query));
        AddApiKey(message);

        await WaitForApiSlotAsync(cancellationToken);
        using var response = await _httpClient.SendAsync(
            message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            _logger.LogWarning("Wallhaven API rate limit reached. RetryAfter={RetryAfter}", response.Headers.RetryAfter?.Delta);
            throw CreateHttpException("Wallhaven API rate limit reached.", response);
        }
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException(
                "Wallhaven rejected the request. Check the API key and the account's allowed content settings.");
        if (!response.IsSuccessStatusCode)
            throw CreateHttpException($"Wallhaven search failed with HTTP {(int)response.StatusCode}.", response);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Wallhaven returned an invalid search response: data array is missing.");
        if (!root.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Wallhaven returned an invalid search response: pagination metadata is missing.");

        var posts = new List<GalleryPost>();
        foreach (var item in data.EnumerateArray())
        {
            if (!TryMapPost(item, out var post))
                continue;
            posts.Add(post);
        }

        var currentPage = ReadInt(meta, "current_page") ?? pageNumber;
        var lastPage = ReadInt(meta, "last_page");
        var total = ReadLong(meta, "total");
        if (parsed.Sorting.Equals("random", StringComparison.OrdinalIgnoreCase) &&
            parsed.Seed is null && ReadString(meta, "seed") is { Length: > 0 } returnedSeed)
            _randomSeeds[GetRandomSeedKey(parsed)] = returnedSeed;
        _logger.LogDebug("Wallhaven search completed. Page={Page} Items={ItemCount} Total={Total}", currentPage, posts.Count, total);
        return new GallerySearchPage(
            posts,
            currentPage,
            lastPage.HasValue && currentPage < lastPage.Value,
            total,
            IsTotalCountExact: total.HasValue,
            TotalPages: lastPage);
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    public Task<int?> GetViewerMediaCountAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<int?>(1);
    }

    public Task<Stream> OpenViewerReadAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        if (mediaIndex != 0)
            throw new ArgumentOutOfRangeException(nameof(mediaIndex),
                "Wallhaven posts expose exactly one viewer image.");
        return OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            EnsureMediaResponse(response, mediaUri);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new WallhavenResponseOwnedStream(stream, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task<GalleryMediaResponse> OpenDownloadAsync(
        Uri mediaUri,
        long offset,
        string? entityTag,
        DateTimeOffset? lastModified,
        CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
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

        var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
                EnsureImageContentType(response.Content.Headers.ContentType?.MediaType, mediaUri);

            return new GalleryMediaResponse(
                content,
                (int)response.StatusCode,
                response.Content.Headers.ContentLength,
                response.Content.Headers.ContentRange?.From,
                response.Content.Headers.ContentRange?.Length,
                response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified,
                () => { response.Dispose(); return ValueTask.CompletedTask; },
                response.Headers.RetryAfter?.Delta,
                response.Headers.RetryAfter?.Date);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public string GetDownloadFileName(GalleryPost post)
    {
        var extension = NormalizeExtension(post.FileExtension);
        return $"wallhaven_{post.Id.ToString(CultureInfo.InvariantCulture)}{extension}";
    }

    public Task<string> DownloadAsync(
        GalleryPost post,
        string destinationDirectory,
        CancellationToken cancellationToken = default) =>
        DownloadResumableAsync(post, destinationDirectory, progress: null, cancellationToken);

    public Task<string> DownloadResumableAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        new ResumableMediaTransferService().DownloadAsync(
            this, post, destinationDirectory, progress, cancellationToken);

    private async Task<string?> FetchRandomSeedAsync(
        WallhavenQuery query,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(_baseUri, "api/v1/search?" + BuildSearchQuery(query, 1)));
        AddApiKey(request);
        await WaitForApiSlotAsync(cancellationToken);
        using var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw CreateHttpException("Wallhaven API rate limit reached while initializing random pagination.", response);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException(
                "Wallhaven rejected the request. Check the API key and the account's allowed content settings.");
        if (!response.IsSuccessStatusCode)
            throw CreateHttpException($"Wallhaven search failed with HTTP {(int)response.StatusCode}.", response);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("meta", out var meta) ||
            meta.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Wallhaven returned no pagination metadata for random search.");
        return ReadString(meta, "seed");
    }

    private static string GetRandomSeedKey(WallhavenQuery query) =>
        string.Join("\u001f",
            query.SearchText, query.Categories, query.Purity, query.Sorting, query.Order,
            query.TopRange, query.MinimumResolution, query.Resolutions, query.Ratios, query.Color);

    private async Task WaitForApiSlotAsync(CancellationToken cancellationToken)
    {
        await _requestGate.WaitAsync(cancellationToken);
        try
        {
            if (_minimumRequestInterval > TimeSpan.Zero && _lastRequestTimestamp != 0)
            {
                var elapsed = Stopwatch.GetElapsedTime(_lastRequestTimestamp);
                var remaining = _minimumRequestInterval - elapsed;
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, cancellationToken);
            }
            _lastRequestTimestamp = Stopwatch.GetTimestamp();
        }
        finally
        {
            _requestGate.Release();
        }
    }

    private void AddApiKey(HttpRequestMessage request)
    {
        if (_apiKey is not null)
            request.Headers.TryAddWithoutValidation("X-API-Key", _apiKey);
    }

    private static string BuildSearchQuery(WallhavenQuery query, int page)
    {
        var parameters = new List<KeyValuePair<string, string>>
        {
            new("page", page.ToString(CultureInfo.InvariantCulture)),
            new("categories", query.Categories),
            new("purity", query.Purity),
            new("sorting", query.Sorting),
            new("order", query.Order)
        };
        if (!string.IsNullOrWhiteSpace(query.SearchText))
            parameters.Add(new("q", query.SearchText));
        if (query.Sorting.Equals("toplist", StringComparison.OrdinalIgnoreCase) && query.TopRange is not null)
            parameters.Add(new("toplist_range", query.TopRange));
        if (query.MinimumResolution is not null)
            parameters.Add(new("atleast", query.MinimumResolution));
        if (query.Resolutions is not null)
            parameters.Add(new("resolutions", query.Resolutions));
        if (query.Ratios is not null)
            parameters.Add(new("ratios", query.Ratios));
        if (query.Color is not null)
            parameters.Add(new("colors", query.Color));
        if (query.Seed is not null)
            parameters.Add(new("seed", query.Seed));

        return string.Join("&", parameters.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
    }

    private static bool TryMapPost(JsonElement item, out GalleryPost post)
    {
        post = default!;
        var externalId = ReadString(item, "id");
        var fileUrl = ReadString(item, "path");
        var thumbs = item.TryGetProperty("thumbs", out var thumbObject) &&
                     thumbObject.ValueKind == JsonValueKind.Object
            ? thumbObject
            : default;
        var previewUrl = ReadString(thumbs, "small") ?? ReadString(thumbs, "large");
        if (string.IsNullOrWhiteSpace(externalId) ||
            !TryParseExternalId(externalId, out var numericId) ||
            !IsHttpsUrl(fileUrl, "w.wallhaven.cc") ||
            !IsHttpsUrl(previewUrl, "th.wallhaven.cc"))
            return false;

        var mime = ReadString(item, "file_type");
        var extension = mime?.ToLowerInvariant() switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/avif" => ".avif",
            _ => Path.GetExtension(new Uri(fileUrl!, UriKind.Absolute).AbsolutePath)
        };
        if (string.IsNullOrWhiteSpace(extension))
            extension = ".img";

        var tags = new List<string>();
        if (item.TryGetProperty("tags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var tag in tagArray.EnumerateArray())
            {
                var name = ReadString(tag, "name");
                if (!string.IsNullOrWhiteSpace(name))
                    tags.Add(name);
            }
        }

        post = new GalleryPost(
            "wallhaven",
            numericId,
            previewUrl!,
            fileUrl!,
            tags,
            ReadInt(item, "dimension_x"),
            ReadInt(item, "dimension_y"),
            ReadLong(item, "file_size"),
            ReadString(item, "purity"),
            extension);
        return true;
    }

    private static bool TryParseExternalId(string value, out long id)
    {
        id = 0;
        if (value.Length is < 1 or > 12)
            return false;
        try
        {
            foreach (var character in value.ToLowerInvariant())
            {
                var digit = character is >= '0' and <= '9'
                    ? character - '0'
                    : character is >= 'a' and <= 'z'
                        ? character - 'a' + 10
                        : -1;
                if (digit < 0)
                    return false;
                id = checked(id * 36 + digit);
            }
            return true;
        }
        catch (OverflowException)
        {
            id = 0;
            return false;
        }
    }

    private static bool IsHttpsUrl(string? value, string expectedHost) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.Equals(expectedHost, StringComparison.OrdinalIgnoreCase);

    private static void ValidateMediaUri(Uri mediaUri)
    {
        ArgumentNullException.ThrowIfNull(mediaUri);
        if (!mediaUri.IsAbsoluteUri || mediaUri.Scheme != Uri.UriSchemeHttps ||
            !(mediaUri.Host.Equals("w.wallhaven.cc", StringComparison.OrdinalIgnoreCase) ||
              mediaUri.Host.Equals("th.wallhaven.cc", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Wallhaven media URLs must use HTTPS on an approved Wallhaven media host.");
    }

    private static void EnsureMediaResponse(HttpResponseMessage response, Uri mediaUri)
    {
        if (!response.IsSuccessStatusCode)
            throw CreateHttpException($"Wallhaven media request failed with HTTP {(int)response.StatusCode}.", response);
        EnsureImageContentType(response.Content.Headers.ContentType?.MediaType, mediaUri);
    }

    private static void EnsureImageContentType(string? mediaType, Uri mediaUri)
    {
        if (!string.IsNullOrWhiteSpace(mediaType) &&
            mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            return;
        throw new InvalidDataException($"Wallhaven returned non-image content for {mediaUri.Host}.");
    }

    private static HttpRequestException CreateHttpException(string message, HttpResponseMessage response)
    {
        var status = response.StatusCode;
        var retryDelay = response.Headers.RetryAfter?.Delta;
        var retryDate = response.Headers.RetryAfter?.Date;
        if (status == HttpStatusCode.TooManyRequests)
            return new GalleryHttpException(message, status, retryDelay, retryDate);
        return new HttpRequestException(message, null, status);
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.TryGetInt32(out var result)
            ? result
            : null;

    private static long? ReadLong(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.TryGetInt64(out var result)
            ? result
            : null;

    private static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return ".jpg";
        var normalized = extension.StartsWith('.') ? extension : "." + extension;
        return normalized.Length <= 8 && normalized.Skip(1).All(char.IsLetterOrDigit)
            ? normalized.ToLowerInvariant()
            : ".jpg";
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsClient)
            _httpClient.Dispose();
        _requestGate.Dispose();
        _randomSeedGate.Dispose();
    }


}
