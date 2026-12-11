using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Diagnostics;

namespace PictureMobver.Infrastructure.Sources.SiteWebView;

/// <summary>
/// Generic collector for sites whose pages are browsed in an authenticated WebView.
/// Browser credentials remain in WebView2; only validated public image URLs are handed
/// to the ordinary download pipeline.
/// </summary>
public sealed class SiteWebViewGalleryProvider : IGallerySourceProvider, IViewerMediaProvider, IDisposable
{
    private readonly object _sync = new();
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly Dictionary<long, GalleryPost> _posts = [];
    private readonly List<long> _order = [];
    private readonly List<GalleryPost> _pending = [];
    private readonly HashSet<string> _seenItems = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenMediaKeys = new(StringComparer.OrdinalIgnoreCase);

    public SiteWebViewGalleryProvider(
        SiteWebViewProfile profile,
        HttpClient? httpClient = null)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _ownsClient = httpClient is null;
        _client = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = false,
            MaxConnectionsPerServer = 8,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public SiteWebViewProfile Profile { get; }
    public string SourceId => Profile.SourceId;
    public string DisplayName => Profile.DisplayName;
    public int CapturedItemCount { get { lock (_sync) return _seenItems.Count; } }
    public int CapturedImageCount { get { lock (_sync) return _posts.Count; } }

    public int PublishCapturedItems(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{DisplayName} WebView returned an invalid capture payload.");

        var added = 0;
        lock (_sync)
        {
            foreach (var item in document.RootElement.EnumerateArray())
            {
                var itemId = GetString(item, "itemId");
                if (string.IsNullOrWhiteSpace(itemId) || itemId.Length > 100 ||
                    itemId.Any(char.IsControl) || _seenItems.Contains(itemId))
                    continue;

                if (!item.TryGetProperty("mediaUrls", out var mediaElement) ||
                    mediaElement.ValueKind != JsonValueKind.Array)
                    continue;

                var mediaUrls = mediaElement.EnumerateArray()
                    .Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString())
                    .Where(value => TryValidateMediaUrl(value, out _, out _))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (mediaUrls.Length == 0)
                    continue;

                var postUrl = GetString(item, "postUrl");
                var title = GetString(item, "title");
                var description = GetString(item, "description");
                var author = GetString(item, "author");
                var tags = ReadTags(item);
                _seenItems.Add(itemId);

                foreach (var rawUrl in mediaUrls)
                {
                    if (!TryValidateMediaUrl(rawUrl, out var mediaUri, out var extension))
                        continue;

                    var mediaKey = mediaUri!.GetLeftPart(UriPartial.Path);
                    if (!_seenMediaKeys.Add(mediaKey))
                        continue;
                    var stableId = CreateStableId(itemId, mediaKey);
                    if (_posts.ContainsKey(stableId))
                        continue;

                    var previewUrl = rawUrl;
                    var candidatePreview = GetString(item, "previewUrl");
                    if (TryValidateMediaUrl(candidatePreview, out var previewUri, out _) &&
                        Path.GetFileName(previewUri!.AbsolutePath).Equals(
                            Path.GetFileName(mediaUri.AbsolutePath), StringComparison.OrdinalIgnoreCase))
                        previewUrl = candidatePreview!;

                    var post = new GalleryPost(
                        SourceId,
                        stableId,
                        previewUrl!,
                        rawUrl!,
                        tags.Prepend(SourceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                        null,
                        null,
                        null,
                        "unknown",
                        extension)
                    {
                        SourcePostUrl = IsSitePageUrl(postUrl) ? postUrl : BuildFallbackPostUrl(itemId),
                        SourceAuthor = string.IsNullOrWhiteSpace(author) ? null : author,
                        SourceText = string.Join(Environment.NewLine,
                            new[] { title, description }.Where(value => !string.IsNullOrWhiteSpace(value))),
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
        lock (_sync)
        {
            var result = _pending.ToArray();
            _pending.Clear();
            return result;
        }
    }

    public Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GalleryPost[] matching;
        lock (_sync)
        {
            var terms = (request.Tags ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(term => !term.Contains(':') && !term.StartsWith('~'))
                .ToArray();
            matching = _order.Select(id => _posts[id]).Where(post =>
            {
                var searchable = string.Join(" ", post.SourceText, post.SourceAuthor, post.TagText);
                return terms.All(term => term.StartsWith('-')
                    ? !searchable.Contains(term[1..], StringComparison.OrdinalIgnoreCase)
                    : searchable.Contains(term, StringComparison.OrdinalIgnoreCase));
            }).ToArray();
        }

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);
        var results = matching.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        return Task.FromResult(new GallerySearchPage(
            results, page, page * pageSize < matching.Length, matching.Length, true,
            Math.Max(1, (int)Math.Ceiling(matching.Length / (double)pageSize))));
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<string>>([]);
    }

    public Task<int?> GetViewerMediaCountAsync(
        GalleryPost post,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<int?>(1);
    }

    public Task<Stream> OpenViewerReadAsync(
        GalleryPost post,
        int mediaIndex,
        CancellationToken cancellationToken = default)
    {
        if (mediaIndex != 0)
            throw new ArgumentOutOfRangeException(nameof(mediaIndex));
        return OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Referrer = Profile.SiteRoot;
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        var response = await _client.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            response.EnsureSuccessStatusCode();
            MediaResponseValidator.EnsureImageContentType(
                response.Content.Headers.ContentType?.MediaType, mediaUri.Host);
            return new ResponseOwnedStream(
                await response.Content.ReadAsStreamAsync(cancellationToken), response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task<string> DownloadAsync(
        GalleryPost post,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var destination = Path.Combine(
            destinationDirectory,
            $"{SourceId.Replace('-', '_')}_{post.Id}{NormalizeExtension(post.FileExtension)}");
        if (File.Exists(destination))
            return destination;

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using var source = await OpenReadAsync(
                new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
            await using (var target = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, 128 * 1024, cancellationToken);
                await target.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
            return destination;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private bool TryValidateMediaUrl(string? value, out Uri? uri, out string extension)
    {
        uri = null;
        extension = ".jpg";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var candidate) ||
            candidate.Scheme != Uri.UriSchemeHttps || !candidate.IsDefaultPort ||
            candidate.UserInfo.Length > 0 || !Profile.IsAllowedMediaHost(candidate.Host))
            return false;

        var path = candidate.AbsolutePath;
        if (SourceId == "rule34-webview" &&
            (System.Text.RegularExpressions.Regex.IsMatch(
                path, @"/(thumbnails?|samples?)/", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
             System.Text.RegularExpressions.Regex.IsMatch(
                path, @"(^|[_-])(thumb|sample|preview)([_-]|\.)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
            return false;

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".avif"))
            return false;

        uri = candidate;
        extension = ext == ".jpeg" ? ".jpg" : ext;
        return true;
    }

    private bool IsSitePageUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        Profile.IsSiteHost(uri.Host);

    private string BuildFallbackPostUrl(string itemId) =>
        SourceId == "rule34-webview"
            ? new Uri(Profile.SiteRoot, "index.php?page=post&s=view&id=" + Uri.EscapeDataString(itemId)).AbsoluteUri
            : new Uri(Profile.SiteRoot, Uri.EscapeDataString(itemId)).AbsoluteUri;

    private void ValidateMediaUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            uri.UserInfo.Length > 0 || !Profile.IsAllowedMediaHost(uri.Host))
            throw new InvalidOperationException(
                $"Only HTTPS media URLs from the configured {DisplayName} hosts are allowed.");
    }

    private static string[] ReadTags(JsonElement item)
    {
        if (!item.TryGetProperty("tags", out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        return value.EnumerateArray()
            .Where(tag => tag.ValueKind == JsonValueKind.String)
            .Select(tag => tag.GetString()?.Trim())
            .Where(tag => !string.IsNullOrWhiteSpace(tag) && tag!.Length <= 100)
            .Select(tag => tag!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(64)
            .ToArray();
    }

    private static long CreateStableId(string itemId, string mediaKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(itemId + "\n" + mediaKey));
        var id = BinaryPrimitives.ReadInt64LittleEndian(hash.AsSpan(0, sizeof(long))) & long.MaxValue;
        return id == 0 ? 1 : id;
    }

    private static string NormalizeExtension(string? value)
    {
        var extension = (value ?? string.Empty).Trim().ToLowerInvariant();
        return extension.Length is >= 2 and <= 8 && extension[0] == '.' &&
               extension[1..].All(char.IsAsciiLetterOrDigit)
            ? extension
            : ".jpg";
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public void Dispose()
    {
        if (_ownsClient)
            _client.Dispose();
    }

    private sealed class ResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
    {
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
            if (disposing) { inner.Dispose(); response.Dispose(); }
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            response.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}

/// <summary>Host allow-list for one site-specific WebView source.</summary>
public sealed record SiteWebViewProfile(
    string SourceId,
    string DisplayName,
    string SiteHost,
    IReadOnlyCollection<string> MediaHostSuffixes)
{
    public Uri SiteRoot => new($"https://{SiteHost}/");

    public bool IsSiteHost(string host) =>
        MatchesHost(host, SiteHost);

    public bool IsAllowedMediaHost(string host) =>
        MediaHostSuffixes.Any(suffix => MatchesHost(host, suffix));

    private static bool MatchesHost(string host, string suffix) =>
        host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase);

    public static SiteWebViewProfile Zerochan { get; } =
        new("zerochan-webview", "Zerochan (WebView)", "zerochan.net", ["zerochan.net"]);

    public static SiteWebViewProfile Rule34 { get; } =
        new("rule34-webview", "Rule34.xxx (WebView)", "rule34.xxx", ["rule34.xxx"]);
}
