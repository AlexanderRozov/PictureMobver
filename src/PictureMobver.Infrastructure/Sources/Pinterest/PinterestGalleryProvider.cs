using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;

namespace PictureMobver.Infrastructure.Sources.Pinterest;

/// <summary>
/// Official Pinterest API v5 board-pins provider. Text search is deliberately not enabled:
/// the partner Pins search endpoint requires separate Pinterest approval.
/// </summary>
public sealed class PinterestGalleryProvider : IGallerySourceProvider, IDisposable
{
    private static readonly Uri ApiBaseUri = new("https://api.pinterest.com/v5/");
    private static readonly Uri MediaReferrer = new("https://www.pinterest.com/");
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly ConcurrentDictionary<(string BoardId, int Page), string> _pageCursors = new();
    private string? _accessToken;
    private bool _disposed;

    public PinterestGalleryProvider(HttpClient? httpClient = null, string? accessToken = null)
    {
        _ownsClient = httpClient is null;
        _client = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 6,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = TimeSpan.FromSeconds(45) };
        SetAccessToken(accessToken);
    }

    public string SourceId => "pinterest";
    public string DisplayName => "Pinterest";
    public bool HasAccessToken => !string.IsNullOrWhiteSpace(Volatile.Read(ref _accessToken));

    public ProviderCapabilities Capabilities => new(
        SupportsSearch: true,
        SupportsTagSuggestions: false,
        SupportsPagination: true,
        SupportsAuthentication: true,
        SupportsCollections: true,
        SupportsMultipleMedia: false,
        SupportsResumableDownloads: true,
        SupportsOriginalMedia: true,
        SupportedFilters: ["board_id"]);

    public void SetAccessToken(string? accessToken)
    {
        var value = string.IsNullOrWhiteSpace(accessToken) ? null : accessToken.Trim();
        if (value is not null &&
            (value.Length < 20 || value.Length > 4096 || value.Any(char.IsControl) || value.Any(char.IsWhiteSpace)))
            throw new ArgumentException("Pinterest access token has an invalid length or contains whitespace.", nameof(accessToken));
        Volatile.Write(ref _accessToken, value);
        _pageCursors.Clear();
    }

    public async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var token = Volatile.Read(ref _accessToken);
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Pinterest is not configured. Add an OAuth access token in Gallery source settings.");

        var boardId = ReadBoardId(request.ToQueryText());
        if (boardId is null)
            throw new NotSupportedException(
                "Pinterest text search is not enabled yet. Enter board_id:<numeric-board-id> to load a board.");

        var pageNumber = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 250);
        var cursor = request.Cursor;
        if (string.IsNullOrWhiteSpace(cursor) && pageNumber > 1 &&
            !_pageCursors.TryGetValue((boardId, pageNumber), out cursor))
            throw new InvalidOperationException(
                "Pinterest bookmark for this page is not available. Restart the Board search from page 1.");

        var query = $"boards/{Uri.EscapeDataString(boardId)}/pins?page_size={pageSize.ToString(CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(cursor))
            query += "&bookmark=" + Uri.EscapeDataString(cursor);

        using var response = await SendApiRequestAsync(new Uri(ApiBaseUri, query), token, cancellationToken);
        await EnsureSuccessAsync(response, "Pinterest board pins");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("items", out var items) ||
            items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Pinterest returned an invalid board-pins response: items array is missing.");

        var posts = new List<GalleryPost>();
        foreach (var item in items.EnumerateArray())
        {
            if (PinterestJsonParser.TryMapPin(item, out var post))
                posts.Add(post);
        }

        var nextCursor = ReadString(root, "bookmark");
        if (string.IsNullOrWhiteSpace(nextCursor))
            nextCursor = null;
        if (nextCursor is not null)
            _pageCursors[(boardId, pageNumber + 1)] = nextCursor;
        else
            _pageCursors.TryRemove((boardId, pageNumber + 1), out _);

        return new GallerySearchPage(
            posts,
            pageNumber,
            nextCursor is not null,
            TotalCount: null,
            IsTotalCountExact: false,
            TotalPages: null)
        {
            NextCursor = nextCursor
        };
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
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
        if (mediaIndex != 0)
            throw new ArgumentOutOfRangeException(nameof(mediaIndex));
        return OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
    }

    public Task<IReadOnlyList<Uri>> ResolveOriginalMediaUrlsAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = new Uri(post.FileUrl, UriKind.Absolute);
        ValidateMediaUri(uri);
        return Task.FromResult<IReadOnlyList<Uri>>([uri]);
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Referrer = MediaReferrer;
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            EnsureImageResponse(response, mediaUri);
            var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new PinterestResponseOwnedStream(content, response);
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
        request.Headers.Referrer = MediaReferrer;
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

    public Task<string> DownloadAsync(
        GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
        DownloadResumableAsync(post, destinationDirectory, null, cancellationToken);

    public Task<string> DownloadResumableAsync(
        GalleryPost post,
        string destinationDirectory,
        IProgress<GalleryDownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        new ResumableMediaTransferService().DownloadAsync(this, post, destinationDirectory, progress, cancellationToken);

    public string GetDownloadFileName(GalleryPost post) =>
        $"pinterest_{post.Id.ToString(CultureInfo.InvariantCulture)}{NormalizeExtension(post.FileExtension)}";

    private async Task<HttpResponseMessage> SendApiRequestAsync(
        Uri uri, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.ParseAdd("application/json");
        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new GalleryHttpException($"{operation} was rate limited.", response.StatusCode,
                response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Pinterest access token is invalid or expired.",
                HttpStatusCode.Forbidden => "Pinterest denied access. Check OAuth scopes and Board permissions.",
                HttpStatusCode.NotFound => "Pinterest board was not found or is not accessible to this account.",
                _ => $"{operation} failed with HTTP {(int)response.StatusCode}."
            };
            throw new GalleryHttpException(message, response.StatusCode,
                response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        }
        await Task.CompletedTask;
    }

    private static string? ReadBoardId(string query)
    {
        foreach (var token in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!token.StartsWith("board_id:", StringComparison.OrdinalIgnoreCase))
                continue;
            var value = token["board_id:".Length..];
            if (value.Length is < 1 or > 32 || !value.All(char.IsAsciiDigit))
                throw new ArgumentException("Pinterest board_id must contain only numeric digits.");
            return value;
        }
        return null;
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void ValidateMediaUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("i.pinimg.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Pinterest media URL host is not trusted.");
    }

    private static void EnsureImageResponse(HttpResponseMessage response, Uri uri)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new GalleryHttpException("Pinterest image server rate limit reached.", response.StatusCode,
                response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        if (!response.IsSuccessStatusCode)
            throw new GalleryHttpException($"Pinterest image request failed with HTTP {(int)response.StatusCode}.",
                response.StatusCode, response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date);
        var type = response.Content.Headers.ContentType?.MediaType;
        if (type is not null && !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Pinterest returned non-image content for {uri.Host}.");
    }

    private static string NormalizeExtension(string? value) =>
        value is { Length: >= 2 and <= 8 } && value[0] == '.' && value[1..].All(char.IsAsciiLetterOrDigit)
            ? value.ToLowerInvariant() : ".jpg";

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsClient)
            _client.Dispose();
    }

    private sealed class PinterestResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
    {
        private bool _disposed;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                inner.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                await inner.DisposeAsync();
                response.Dispose();
            }
            GC.SuppressFinalize(this);
        }
    }
}
