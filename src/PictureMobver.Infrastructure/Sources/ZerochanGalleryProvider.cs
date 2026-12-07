using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Application.Gallery;
using PictureMobver.Infrastructure.Downloads;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>Zerochan read-only JSON API adapter.</summary>
public sealed class ZerochanGalleryProvider : IResumableGalleryDownloadProvider, IDisposable
{
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly Uri _baseUri;
    private string _userAgent;
    private readonly SemaphoreSlim _searchGate = new(1, 1);
    private long _lastSearchTimestamp;
    private bool _disposed;

    public ZerochanGalleryProvider(HttpClient? httpClient = null, string userName = "PictureMobver")
    {
        _baseUri = new Uri("https://www.zerochan.net/");
        _userAgent = BuildUserAgent(userName);
        _ownsClient = httpClient is null;
        _client = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 4,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = TimeSpan.FromSeconds(30) };

    }

    public void SetUserName(string? userName) =>
        Volatile.Write(ref _userAgent, BuildUserAgent(userName));

    private static string BuildUserAgent(string? userName)
    {
        var value = string.IsNullOrWhiteSpace(userName) ? "PictureMobver" : userName.Trim();
        if (value.Length > 64 || value.Any(char.IsControl) || value.Contains('(') || value.Contains(')'))
            throw new ArgumentException("Zerochan username must be at most 64 printable characters.", nameof(userName));
        return $"PictureMobver/0.2 ({value})";
    }

    public string SourceId => "zerochan";
    public string DisplayName => "Zerochan";
    public bool SupportsResumableTransfer => true;
    public ProviderCapabilities Capabilities => new(
        SupportsSearch: true,
        SupportsTagSuggestions: false,
        SupportsPagination: true,
        SupportsAuthentication: false,
        SupportsCollections: false,
        SupportsMultipleMedia: false,
        SupportsResumableDownloads: true,
        SupportsOriginalMedia: true,
        SupportedFilters: ["sort", "time", "dimension", "color", "strict"]);

    public async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 250);
        var query = ParseQuery(request.ToQueryText());
        var path = query.Tags.Count == 0
            ? string.Empty
            : string.Join(",", query.Tags.Select(Uri.EscapeDataString));
        var parameters = new List<string> { "json", $"p={page}", $"l={limit}" };
        if (query.Sort is not null) parameters.Add("s=" + Uri.EscapeDataString(query.Sort));
        if (query.Time is not null) parameters.Add("t=" + Uri.EscapeDataString(query.Time));
        if (query.Dimension is not null) parameters.Add("d=" + Uri.EscapeDataString(query.Dimension));
        if (query.Color is not null) parameters.Add("c=" + Uri.EscapeDataString(query.Color));
        if (query.Strict) parameters.Add("strict");
        var uri = new Uri(_baseUri, path + "?" + string.Join("&", parameters));

        await WaitForSearchSlotAsync(cancellationToken);
        using var response = await SendAsync(HttpMethod.Get, uri, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var items = FindItems(root);
        var posts = new List<GalleryPost>();
        foreach (var item in items)
        {
            if (TryMapPost(item, out var post))
                posts.Add(post);
        }

        var total = ReadLong(root, "total") ?? ReadLong(root, "count");
        var responsePage = ReadInt(root, "page") ?? page;
        var responseLimit = ReadInt(root, "limit") ?? limit;
        var hasMore = total.HasValue
            ? (long)responsePage * responseLimit < total.Value
            : posts.Count >= responseLimit;
        return new GallerySearchPage(posts, responsePage, hasMore, total,
            IsTotalCountExact: total.HasValue);
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.UserAgent.ParseAdd(Volatile.Read(ref _userAgent));
        request.Headers.Referrer = _baseUri;
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        request.Dispose();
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
        request.Headers.UserAgent.ParseAdd(Volatile.Read(ref _userAgent));
        request.Headers.Referrer = _baseUri;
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
        $"zerochan_{post.Id.ToString(CultureInfo.InvariantCulture)}{NormalizeExtension(post.FileExtension)}";

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri uri, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.UserAgent.ParseAdd(Volatile.Read(ref _userAgent));
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Referrer = _baseUri;
        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }

    private async Task WaitForSearchSlotAsync(CancellationToken token)
    {
        await _searchGate.WaitAsync(token);
        try
        {
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _lastSearchTimestamp);
            var elapsed = now - last;
            if (last != 0 && elapsed < 1100)
                await Task.Delay(TimeSpan.FromMilliseconds(1100 - elapsed), token);
            Interlocked.Exchange(ref _lastSearchTimestamp, Environment.TickCount64);
        }
        finally { _searchGate.Release(); }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw CreateHttpException("Zerochan API rate limit reached.", response);
        if (!response.IsSuccessStatusCode)
            throw CreateHttpException($"Zerochan request failed with HTTP {(int)response.StatusCode}.", response);
        await Task.CompletedTask;
    }

    private static GalleryHttpException CreateHttpException(string message, HttpResponseMessage response) =>
        new(message, response.StatusCode, response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);

    private static IEnumerable<JsonElement> FindItems(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return root.EnumerateArray().ToArray();
        foreach (var name in new[] { "items", "data", "images" })
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array)
                return value.EnumerateArray().ToArray();
        throw new InvalidDataException("Zerochan returned an unrecognized JSON response: image list is missing.");
    }

    private static bool TryMapPost(JsonElement item, out GalleryPost post)
    {
        post = null!;
        var id = ReadLong(item, "id");
        var file = ReadString(item, "full") ?? ReadString(item, "url");
        var preview = ReadString(item, "url") ?? file;
        if (id is null || string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(preview))
            return false;

        var tags = new List<string>();
        if (item.TryGetProperty("tags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var tag in tagArray.EnumerateArray())
            {
                var value = tag.ValueKind == JsonValueKind.String ? tag.GetString() : ReadString(tag, "name");
                if (!string.IsNullOrWhiteSpace(value)) tags.Add(value);
            }
        }

        var extension = Path.GetExtension(new Uri(file).AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";
        post = new GalleryPost("zerochan", id.Value, preview, file, tags,
            ReadInt(item, "width"), ReadInt(item, "height"), ReadLong(item, "size"),
            ReadString(item, "rating"), extension);
        return true;
    }

    private static (List<string> Tags, string? Sort, string? Time, string? Dimension, string? Color, bool Strict)
        ParseQuery(string query)
    {
        var tags = new List<string>();
        string? sort = null, time = null, dimension = null, color = null;
        var strict = false;
        foreach (var token in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = token.IndexOf(':');
            if (separator <= 0) { tags.Add(token); continue; }
            var key = token[..separator].ToLowerInvariant();
            var value = token[(separator + 1)..];
            switch (key)
            {
                case "sort": sort = value.ToLowerInvariant() switch { "id" or "fav" => value.ToLowerInvariant(), _ => throw new ArgumentException("Zerochan sort must be 'id' or 'fav'.") }; break;
                case "time": time = value is "0" or "1" or "2" ? value : throw new ArgumentException("Zerochan time filter must be 0, 1 or 2."); break;
                case "dimension": dimension = value.ToLowerInvariant() is "large" or "huge" or "landscape" or "portrait" or "square" ? value.ToLowerInvariant() : throw new ArgumentException("Unsupported Zerochan dimension filter."); break;
                case "color": color = value; break;
                case "strict": strict = value is "1" or "true"; break;
                default: tags.Add(token); break;
            }
        }
        return (tags, sort, time, dimension, color, strict);
    }

    private static void ValidateMediaUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("zerochan.net", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".zerochan.net", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Zerochan media URL host is not trusted.");
    }

    private static void EnsureImageResponse(HttpResponseMessage response, Uri uri)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw CreateHttpException("Zerochan media rate limit reached.", response);
        if (!response.IsSuccessStatusCode)
            throw CreateHttpException($"Zerochan media request failed with HTTP {(int)response.StatusCode}.", response);
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Zerochan returned non-image content for {uri.Host}.");
    }

    private static string NormalizeExtension(string? extension)
    {
        var value = extension?.Trim().ToLowerInvariant() ?? ".jpg";
        return value.Length is >= 2 and <= 8 && value[0] == '.' && value[1..].All(char.IsAsciiLetterOrDigit)
            ? value : ".jpg";
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? ReadLong(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.TryGetInt64(out var number) ? number : null;

    private static int? ReadInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.TryGetInt32(out var number) ? number : null;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _searchGate.Dispose();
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
