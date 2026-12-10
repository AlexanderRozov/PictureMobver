using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Diagnostics;

namespace PictureMobver.Infrastructure.Sources.Pinterest;

/// <summary>
/// Receives Pins discovered in an authenticated Pinterest WebView. It never reads
/// browser cookies or credentials; media is downloaded separately from the public CDN.
/// </summary>
public sealed class PinterestWebViewGalleryProvider : IGallerySourceProvider, IViewerMediaProvider, IDisposable
{
    private readonly object _sync = new();
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly Dictionary<long, GalleryPost> _posts = [];
    private readonly List<long> _order = [];
    private readonly List<GalleryPost> _pending = [];
    private readonly HashSet<string> _seenPinIds = new(StringComparer.Ordinal);

    public PinterestWebViewGalleryProvider(HttpClient? httpClient = null)
    {
        _ownsClient = httpClient is null;
        _client = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 8,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = TimeSpan.FromSeconds(45) };
    }

    public string SourceId => "pinterest-webview";
    public string DisplayName => "Pinterest (WebView)";
    public int CapturedPinCount { get { lock (_sync) return _seenPinIds.Count; } }
    public int CapturedImageCount { get { lock (_sync) return _posts.Count; } }

    public int PublishCapturedPins(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Pinterest WebView returned an invalid capture payload.");

        var added = 0;
        lock (_sync)
        {
            foreach (var pin in document.RootElement.EnumerateArray())
            {
                var id = GetString(pin, "pinId");
                if (string.IsNullOrWhiteSpace(id) || id.Length > 40 || !id.All(char.IsAsciiDigit) ||
                    _seenPinIds.Contains(id))
                    continue;

                var postUrl = GetString(pin, "postUrl");
                var title = GetString(pin, "title");
                var description = GetString(pin, "description");
                if (!pin.TryGetProperty("mediaUrls", out var urls) || urls.ValueKind != JsonValueKind.Array)
                    continue;

                var validMedia = urls.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString())
                    .Where(value => TryNormalizeMediaUrl(value, out _, out _, out _, out _))
                    .ToArray();
                if (validMedia.Length == 0)
                    continue;
                _seenPinIds.Add(id);

                foreach (var rawMediaUrl in validMedia)
                {
                    if (!TryNormalizeMediaUrl(rawMediaUrl, out var preview, out var original, out var extension, out var mediaKey))
                        continue;

                    var stableId = CreateStableId(id, mediaKey);
                    if (_posts.ContainsKey(stableId))
                        continue;

                    var post = new GalleryPost(
                        SourceId, stableId, preview, original, Array.Empty<string>(),
                        null, null, null, "unknown", extension)
                    {
                        SourcePostUrl = IsPinterestPinUrl(postUrl) ? postUrl : $"https://www.pinterest.com/pin/{id}/",
                        SourceText = string.Join(Environment.NewLine,
                            new[] { title, description }.Where(x => !string.IsNullOrWhiteSpace(x))),
                        MediaKey = mediaKey
                    };
                    _posts.Add(stableId, post);
                    _order.Add(stableId);
                    _pending.Add(post);
                    added++;
                }
            }
        }
        return added;
    }

    public IReadOnlyList<GalleryPost> DrainPendingDownloadPosts()
    {
        lock (_sync) { var result = _pending.ToArray(); _pending.Clear(); return result; }
    }

    public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GalleryPost[] matching;
        lock (_sync)
        {
            var terms = (request.Tags ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(x => !x.Contains(':') && !x.StartsWith('~'))
                .ToArray();
            matching = _order.Select(id => _posts[id]).Where(post =>
            {
                var text = post.SourceText ?? string.Empty;
                return terms.All(term => term.StartsWith('-')
                    ? !text.Contains(term[1..], StringComparison.OrdinalIgnoreCase)
                    : text.Contains(term, StringComparison.OrdinalIgnoreCase));
            }).ToArray();
        }
        var page = Math.Max(1, request.Page);
        var size = Math.Clamp(request.PageSize, 1, 200);
        var results = matching.Skip((page - 1) * size).Take(size).ToArray();
        return Task.FromResult(new GallerySearchPage(results, page, page * size < matching.Length,
            matching.Length, true, Math.Max(1, (int)Math.Ceiling(matching.Length / (double)size))));
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<string>>([]);
    }

    public Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<int?>(1);
    }

    public Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
    {
        if (mediaIndex != 0) throw new ArgumentOutOfRangeException(nameof(mediaIndex));
        return OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Referrer = new Uri("https://www.pinterest.com/");
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            response.EnsureSuccessStatusCode();
            MediaResponseValidator.EnsureImageContentType(response.Content.Headers.ContentType?.MediaType, mediaUri.Host);
            return new ResponseOwnedStream(await response.Content.ReadAsStreamAsync(cancellationToken), response);
        }
        catch { response.Dispose(); throw; }
    }

    public async Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var extension = NormalizeExtension(post.FileExtension);
        var destination = Path.Combine(destinationDirectory, $"pinterest_web_{post.Id}{extension}");
        if (File.Exists(destination)) return destination;
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using var source = await OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
            await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, 128 * 1024, cancellationToken);
                await target.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool TryNormalizeMediaUrl(string? raw, out string preview, out string original, out string extension, out string key)
    {
        preview = original = key = string.Empty;
        extension = ".jpg";
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("i.pinimg.com", StringComparison.OrdinalIgnoreCase))
            return false;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[0].Equals("originals", StringComparison.OrdinalIgnoreCase) &&
            !parts[0].Equals("564x", StringComparison.OrdinalIgnoreCase) &&
            !parts[0].Equals("474x", StringComparison.OrdinalIgnoreCase) &&
            !parts[0].Equals("236x", StringComparison.OrdinalIgnoreCase) &&
            !parts[0].Equals("1200x", StringComparison.OrdinalIgnoreCase) &&
            !parts[0].Equals("736x", StringComparison.OrdinalIgnoreCase) &&
            !parts[0].Equals("170x", StringComparison.OrdinalIgnoreCase))
            return false;
        key = string.Join('/', parts.Skip(1));
        var ext = Path.GetExtension(uri.AbsolutePath);
        if (ext.Length is >= 2 and <= 8) extension = NormalizeExtension(ext);
        var originalBuilder = new UriBuilder(uri);
        originalBuilder.Path = "/originals/" + key;
        original = originalBuilder.Uri.AbsoluteUri;
        var previewBuilder = new UriBuilder(uri);
        previewBuilder.Path = "/236x/" + key;
        preview = previewBuilder.Uri.AbsoluteUri;
        return true;
    }

    private static bool IsPinterestPinUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("pinterest.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("www.pinterest.com", StringComparison.OrdinalIgnoreCase)) &&
        uri.AbsolutePath.StartsWith("/pin/", StringComparison.OrdinalIgnoreCase);

    private static void ValidateMediaUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("i.pinimg.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only HTTPS i.pinimg.com media URLs are allowed.");
    }

    private static long CreateStableId(string pinId, string mediaKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(pinId + "\n" + mediaKey));
        var id = BinaryPrimitives.ReadInt64LittleEndian(hash.AsSpan(0, sizeof(long))) & long.MaxValue;
        return id == 0 ? 1 : id;
    }

    private static string NormalizeExtension(string? value)
    {
        var ext = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (ext.Length is < 2 or > 8 || ext[0] != '.' || !ext[1..].All(char.IsAsciiLetterOrDigit))
            return ".jpg";
        return ext;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public void Dispose() { if (_ownsClient) _client.Dispose(); }

    private sealed class ResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); response.Dispose(); } base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); response.Dispose(); GC.SuppressFinalize(this); }
    }
}
