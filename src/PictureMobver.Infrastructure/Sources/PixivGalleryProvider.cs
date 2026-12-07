using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Application.Gallery;
using PictureMobver.Infrastructure.Downloads;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>Pixiv public AJAX search adapter. PHPSESSID can be supplied for account-gated results.</summary>
public sealed class PixivGalleryProvider : IResumableGalleryDownloadProvider, IDisposable
{
    private static readonly Uri SiteUri = new("https://www.pixiv.net/");
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private string? _sessionId;
    private readonly ConcurrentDictionary<long, IReadOnlyList<Uri>> _pageUrls = new();
    private readonly SemaphoreSlim _pageGate = new(4, 4);
    private bool _disposed;

    public PixivGalleryProvider(HttpClient? httpClient = null, string? sessionId = null)
    {
        SetSessionId(sessionId);
        _ownsClient = httpClient is null;
        _client = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 6,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = TimeSpan.FromSeconds(45) };

        if (_client.DefaultRequestHeaders.UserAgent.Count == 0)
            _client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Safari/537.36");
    }

    public void SetSessionId(string? sessionId)
    {
        var value = string.IsNullOrWhiteSpace(sessionId) ? null : sessionId.Trim();
        if (value is not null &&
            (value.Length > 256 || value.Length < 8 ||
             value.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-')))
            throw new ArgumentException("Pixiv PHPSESSID contains invalid characters or has an invalid length.", nameof(sessionId));

        Volatile.Write(ref _sessionId, value);
    }

    public bool HasSession => !string.IsNullOrEmpty(Volatile.Read(ref _sessionId));

    public string SourceId => "pixiv";
    public string DisplayName => "Pixiv";
    public bool SupportsResumableTransfer => true;
    public ProviderCapabilities Capabilities => new(
        SupportsSearch: true,
        SupportsTagSuggestions: false,
        SupportsPagination: true,
        SupportsAuthentication: true,
        SupportsCollections: true,
        SupportsMultipleMedia: true,
        SupportsResumableDownloads: true,
        SupportsOriginalMedia: true,
        SupportedFilters: ["order", "mode", "s_mode", "type", "ai_type"]);

    public async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var page = Math.Max(1, request.Page);
        var query = ParseQuery(request.ToQueryText());
        var pageSize = Math.Clamp(request.PageSize, 1, 60);
        var parameters = new Dictionary<string, string>
        {
            ["word"] = query.Word,
            ["order"] = query.Order,
            ["mode"] = query.Mode,
            ["p"] = page.ToString(CultureInfo.InvariantCulture),
            ["s_mode"] = query.SearchMode,
            ["type"] = query.Type,
            ["lang"] = "en"
        };
        if (query.AiType is not null) parameters["ai_type"] = query.AiType;
        var encoded = string.Join("&", parameters.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        var uri = new Uri(SiteUri, "ajax/search/illustrations/" +
            Uri.EscapeDataString(query.Word) + "?" + encoded);

        using var response = await SendAsync(uri, cancellationToken);
        await EnsureSuccessAsync(response, "Pixiv search");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var body = GetObject(document.RootElement, "body");
        var results = GetObject(body, "illustManga");
        if (!results.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Pixiv returned an invalid search response: illustration list is missing.");

        var posts = new List<GalleryPost>();
        foreach (var item in data.EnumerateArray().Take(pageSize))
        {
            if (TryMapPost(item, out var post))
                posts.Add(post);
        }

        var total = ReadLong(results, "total");
        var lastPage = ReadInt(results, "lastPage");
        return new GallerySearchPage(posts, page, lastPage.HasValue ? page < lastPage.Value : posts.Count == pageSize,
            total, IsTotalCountExact: total.HasValue, TotalPages: lastPage);
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    public async Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
        (await GetPageUrlsAsync(post.Id, cancellationToken)).Count;

    public async Task<Stream> OpenViewerReadAsync(
        GalleryPost post, CancellationToken cancellationToken = default) =>
        await OpenViewerReadAsync(post, 0, cancellationToken);

    public async Task<Stream> OpenViewerReadAsync(
        GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
    {
        var pages = await GetPageUrlsAsync(post.Id, cancellationToken);
        if ((uint)mediaIndex >= (uint)pages.Count)
            throw new ArgumentOutOfRangeException(nameof(mediaIndex));
        return await OpenReadAsync(pages[mediaIndex], cancellationToken);
    }

    public async Task<IReadOnlyList<Uri>> ResolveOriginalMediaUrlsAsync(
        GalleryPost post, CancellationToken cancellationToken = default) =>
        await GetPageUrlsAsync(post.Id, cancellationToken);

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Referrer = SiteUri;
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            EnsureImageResponse(response, mediaUri);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new ResponseOwnedStream(stream, response);
        }
        catch { response.Dispose(); throw; }
    }

    public async Task<GalleryMediaResponse> OpenDownloadAsync(
        Uri mediaUri, long offset, string? entityTag, DateTimeOffset? lastModified,
        CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Referrer = SiteUri;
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

        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
                EnsureImageResponse(response, mediaUri);
            return new GalleryMediaResponse(
                content, (int)response.StatusCode, response.Content.Headers.ContentLength,
                response.Content.Headers.ContentRange?.From, response.Content.Headers.ContentRange?.Length,
                response.Headers.ETag?.ToString(), response.Content.Headers.LastModified,
                () => { response.Dispose(); return ValueTask.CompletedTask; },
                response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        }
        catch { response.Dispose(); throw; }
    }

    public Task<string> DownloadAsync(
        GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        DownloadResumableAsync(post, destinationDirectory, null, cancellationToken);

    public Task<string> DownloadResumableAsync(
        GalleryPost post, string destinationDirectory, IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        new ResumableMediaTransferService().DownloadAsync(this, post, destinationDirectory, progress, cancellationToken);

    public string GetDownloadFileName(GalleryPost post) =>
        $"pixiv_{post.Id.ToString(CultureInfo.InvariantCulture)}{NormalizeExtension(post.FileExtension)}";

    private async Task<IReadOnlyList<Uri>> GetPageUrlsAsync(long id, CancellationToken token)
    {
        if (_pageUrls.TryGetValue(id, out var cached)) return cached;
        await _pageGate.WaitAsync(token);
        try
        {
            if (_pageUrls.TryGetValue(id, out cached)) return cached;
            var uri = new Uri(SiteUri, $"ajax/illust/{id.ToString(CultureInfo.InvariantCulture)}/pages?lang=en");
            using var response = await SendAsync(uri, token);
            await EnsureSuccessAsync(response, "Pixiv illustration pages");
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            if (!document.RootElement.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Pixiv returned an invalid illustration pages response.");
            var urls = body.EnumerateArray()
                .Select(item => ReadString(GetObject(item, "urls"), "original"))
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => new Uri(value!, UriKind.Absolute))
                .ToArray();
            if (urls.Length == 0)
                throw new InvalidDataException($"Pixiv illustration {id} has no original image URLs.");
            foreach (var url in urls) ValidateMediaUri(url);
            _pageUrls[id] = urls;
            return urls;
        }
        finally { _pageGate.Release(); }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Referrer = SiteUri;
        request.Headers.Accept.ParseAdd("application/json");
        var sessionId = Volatile.Read(ref _sessionId);
        if (!string.IsNullOrEmpty(sessionId))
            request.Headers.TryAddWithoutValidation("Cookie", "PHPSESSID=" + sessionId);
        request.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new GalleryHttpException($"{operation} was rate limited.", response.StatusCode,
                response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        if (!response.IsSuccessStatusCode)
            throw new GalleryHttpException($"{operation} failed with HTTP {(int)response.StatusCode}.",
                response.StatusCode, response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        await Task.CompletedTask;
    }

    private static bool TryMapPost(JsonElement item, out GalleryPost post)
    {
        post = null!;
        var id = ReadLong(item, "id");
        var preview = ReadString(item, "url");
        if (id is null || string.IsNullOrWhiteSpace(preview)) return false;
        var tags = new List<string>();
        if (item.TryGetProperty("tags", out var tagObject) &&
            tagObject.ValueKind == JsonValueKind.Object &&
            tagObject.TryGetProperty("tags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var tag in tagArray.EnumerateArray())
                if (ReadString(tag, "tag") is { Length: > 0 } value) tags.Add(value);
        }

        var file = ConvertToOriginalCandidate(preview, id.Value);
        var extension = Path.GetExtension(new Uri(file).AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";
        post = new GalleryPost("pixiv", id.Value, preview, file, tags,
            ReadInt(item, "width"), ReadInt(item, "height"), ReadLong(item, "fileSize"),
            ReadString(item, "illustType"), extension);
        return true;
    }

    private static string ConvertToOriginalCandidate(string preview, long id)
    {
        var uri = new Uri(preview, UriKind.Absolute);
        var path = uri.AbsolutePath
            .Replace("/c/250x250_80_a2/img-master/", "/img-original/", StringComparison.OrdinalIgnoreCase)
            .Replace("/c/540x540_70/img-master/", "/img-original/", StringComparison.OrdinalIgnoreCase)
            .Replace("/img-master/", "/img-original/", StringComparison.OrdinalIgnoreCase)
            .Replace("_master1200", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("_square1200", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("_custom1200", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (!path.Contains("/img-original/", StringComparison.OrdinalIgnoreCase))
            path = $"/img-original/{id}_p0.jpg";
        return new UriBuilder(uri) { Path = path }.Uri.AbsoluteUri;
    }

    private static (string Word, string Order, string Mode, string SearchMode, string Type, string? AiType)
        ParseQuery(string query)
    {
        var words = new List<string>();
        var order = "date_d";
        var mode = "safe";
        var searchMode = "s_tag_full";
        var type = "illust_and_ugoira";
        string? aiType = null;
        foreach (var token in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var index = token.IndexOf(':');
            if (index <= 0) { words.Add(token); continue; }
            var key = token[..index].ToLowerInvariant();
            var value = token[(index + 1)..];
            switch (key)
            {
                case "order": order = value is "date_d" or "date" ? "date_d" : value is "popular_d" or "popular" ? "popular_d" : throw new ArgumentException("Pixiv order must be date_d or popular_d."); break;
                case "mode": mode = value is "safe" or "all" ? value : throw new ArgumentException("Pixiv mode must be safe or all."); break;
                case "s_mode": searchMode = value is "s_tag" or "s_tag_full" or "s_tc" ? value : throw new ArgumentException("Unsupported Pixiv search mode."); break;
                case "type": type = value is "illust" or "illust_and_ugoira" or "manga" ? value : throw new ArgumentException("Unsupported Pixiv artwork type."); break;
                case "ai_type": aiType = value is "0" or "1" or "2" ? value : throw new ArgumentException("Pixiv ai_type must be 0, 1 or 2."); break;
                default: words.Add(token); break;
            }
        }
        return (string.Join(' ', words), order, mode, searchMode, type, aiType);
    }

    private static JsonElement GetObject(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Object ? value : default;

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? ReadLong(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            return number;
        return value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)
                ? number : null;
    }

    private static int? ReadInt(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number;
        return value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)
                ? number : null;
    }

    private static void ValidateMediaUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("i.pximg.net", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Pixiv media URL host is not trusted.");
    }

    private static void EnsureImageResponse(HttpResponseMessage response, Uri uri)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new GalleryHttpException("Pixiv image server rate limit reached.", response.StatusCode,
                response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        if (!response.IsSuccessStatusCode)
            throw new GalleryHttpException($"Pixiv image request failed with HTTP {(int)response.StatusCode}.",
                response.StatusCode, response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        var type = response.Content.Headers.ContentType?.MediaType;
        if (type is not null && !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Pixiv returned non-image content for {uri.Host}.");
    }

    private static string NormalizeExtension(string? value) =>
        value is { Length: >= 2 and <= 8 } && value[0] == '.' && value[1..].All(char.IsAsciiLetterOrDigit)
            ? value.ToLowerInvariant() : ".jpg";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pageGate.Dispose();
        if (_ownsClient) _client.Dispose();
    }

    private sealed class ResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); response.Dispose(); } base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); response.Dispose(); GC.SuppressFinalize(this); }
    }
}
