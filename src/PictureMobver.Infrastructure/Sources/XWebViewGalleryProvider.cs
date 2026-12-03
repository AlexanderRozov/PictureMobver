using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// Receives media discovered in the user's authenticated X WebView and exposes it
/// through the same gallery provider contract as the image-board sources.
/// The provider never reads browser cookies or credentials.
/// </summary>
public sealed class XWebViewGalleryProvider : IGallerySourceProvider, IDisposable
{
    private readonly object _sync = new();
    private readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 8,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = TimeSpan.FromSeconds(45)
    };

    private readonly Dictionary<long, GalleryPost> _postsById = [];
    private readonly List<long> _captureOrder = [];
    private readonly List<GalleryPost> _pendingDownloadPosts = [];
    private readonly HashSet<string> _seenTweetIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _tweetIdsWithImages = new(StringComparer.Ordinal);

    public XWebViewGalleryProvider()
    {
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PictureMobver/0.2 (X gallery media)");
    }

    public string SourceId => "x";
    public string DisplayName => "X / Twitter";

    /// <summary>Accepts the JSON payload produced by the X Browser page's capture script.</summary>
    public int PublishCapturedPosts(string json, bool includeQuoted = false)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("X Browser returned an invalid capture payload.");

        var added = 0;
        lock (_sync)
        {
            foreach (var tweet in document.RootElement.EnumerateArray())
            {
                var tweetId = GetString(tweet, "tweetId");
                if (string.IsNullOrWhiteSpace(tweetId) ||
                    !long.TryParse(tweetId, out _))
                    continue;

                if (!_seenTweetIds.Add(tweetId)) continue;
                var isQuoted = tweet.TryGetProperty("isQuoted", out var quotedValue) && quotedValue.ValueKind == JsonValueKind.True;
                var postUrl = GetString(tweet, "postUrl");
                var author = GetString(tweet, "author");
                var text = GetString(tweet, "text");
                if (!tweet.TryGetProperty("mediaUrls", out var mediaUrls) ||
                    mediaUrls.ValueKind != JsonValueKind.Array)
                    continue;

                if (isQuoted && !includeQuoted) continue;

                foreach (var mediaElement in mediaUrls.EnumerateArray())
                {
                    if (mediaElement.ValueKind != JsonValueKind.String)
                        continue;

                    var rawUrl = mediaElement.GetString();
                    if (!TryNormalizeMediaUrl(rawUrl, out var previewUrl, out var fileUrl, out var extension, out var mediaKey))
                        continue;

                    var id = CreateStableMediaId(tweetId, mediaKey);
                    if (_postsById.ContainsKey(id))
                        continue;

                    var tags = string.IsNullOrWhiteSpace(author)
                        ? new[] { "x" }
                        : new[] { "x", author.TrimStart('@') };

                    var post = new GalleryPost(
                        SourceId,
                        id,
                        previewUrl,
                        fileUrl,
                        tags,
                        null,
                        null,
                        null,
                        "unknown",
                        extension)
                    {
                        SourcePostUrl = string.IsNullOrWhiteSpace(postUrl) ? null : postUrl,
                        SourceAuthor = string.IsNullOrWhiteSpace(author) ? null : author,
                        SourceText = string.IsNullOrWhiteSpace(text) ? null : text,
                        MediaKey = mediaKey
                    };

                    _postsById.Add(id, post);
                    _captureOrder.Add(id);
                    _pendingDownloadPosts.Add(post);
                    _tweetIdsWithImages.Add(tweetId);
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
            var posts = _pendingDownloadPosts.ToArray();
            _pendingDownloadPosts.Clear();
            return posts;
        }
    }

    public int CapturedPostCount { get { lock (_sync) return _seenTweetIds.Count; } }
    public int CapturedImageCount { get { lock (_sync) return _postsById.Count; } }
    public int PostsWithImagesCount { get { lock (_sync) return _tweetIdsWithImages.Count; } }

    public Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        GalleryPost[] matching;
        lock (_sync)
        {
            var query = (request.Tags ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(term => !term.Contains(':') && !term.StartsWith('~'))
                .ToArray();
            matching = _captureOrder
                .AsEnumerable()
                .Select(id => _postsById[id])
                .Where(post => MatchesQuery(post, query))
                .ToArray();
        }

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);
        var skip = (page - 1) * pageSize;
        var posts = matching.Skip(skip).Take(pageSize).ToArray();
        var hasMore = skip + posts.Length < matching.Length;

        return Task.FromResult(new GallerySearchPage(
            posts,
            page,
            hasMore,
            matching.Length,
            true,
            Math.Max(1, (int)Math.Ceiling(matching.Length / (double)pageSize))));
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalized = prefix.Trim().TrimStart('@');
        if (normalized.Length < 2)
            return Task.FromResult<IReadOnlyList<string>>([]);

        lock (_sync)
        {
            IReadOnlyList<string> tags = _postsById.Values
                .Select(post => post.SourceAuthor)
                .Where(author => !string.IsNullOrWhiteSpace(author))
                .Select(author => "@" + author!.TrimStart('@'))
                .Where(author => author.Contains(normalized, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToArray();
            return Task.FromResult(tags);
        }
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, mediaUri);
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        try
        {
            response.EnsureSuccessStatusCode();
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null &&
                (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
                 mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"X media host returned {mediaType} instead of an image.");

            return new ResponseOwnedStream(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                response);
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
        var extension = NormalizeExtension(post.FileExtension);
        var destination = Path.Combine(destinationDirectory, $"x_{post.Id}{extension}");
        if (File.Exists(destination))
        {
            XWebViewDiagnostics.Log($"FILE_ALREADY_EXISTS postId={post.Id} path={destination}");
            return destination;
        }

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            XWebViewDiagnostics.Log($"DOWNLOAD_STARTED postId={post.Id} destination={destination}");
            if (!Uri.TryCreate(post.FileUrl, UriKind.Absolute, out var mediaUri))
                throw new InvalidDataException($"X media URL is invalid for item #{post.Id}.");

            await using var source = await OpenReadAsync(mediaUri, cancellationToken);
            await using (var target = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, 128 * 1024, cancellationToken);
                await target.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
            XWebViewDiagnostics.Log($"FILE_SAVED postId={post.Id} bytes={new FileInfo(destination).Length} path={destination}");
            return destination;
        }
        catch (Exception ex)
        {
            XWebViewDiagnostics.Log($"DOWNLOAD_FAILED postId={post.Id}", ex);
            throw;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public void Dispose() => _httpClient.Dispose();

    private static bool MatchesQuery(GalleryPost post, IReadOnlyList<string> terms)
    {
        if (terms.Count == 0)
            return true;

        var searchable = string.Concat(post.SourceAuthor, " ", post.SourceText, " ", post.TagText);
        foreach (var term in terms)
        {
            if (term.StartsWith("-", StringComparison.Ordinal))
            {
                if (searchable.Contains(term[1..], StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            else if (!searchable.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryNormalizeMediaUrl(
        string? rawUrl,
        out string previewUrl,
        out string fileUrl,
        out string extension,
        out string mediaKey)
    {
        previewUrl = string.Empty;
        fileUrl = string.Empty;
        extension = ".jpg";
        mediaKey = string.Empty;

        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("pbs.twimg.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Contains("/media/", StringComparison.OrdinalIgnoreCase))
            return false;

        mediaKey = uri.AbsolutePath[(uri.AbsolutePath.LastIndexOf('/') + 1)..];
        if (string.IsNullOrWhiteSpace(mediaKey))
            return false;

        var query = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !part.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var format = query
            .Select(part => part.Split('=', 2))
            .Where(parts => parts.Length == 2 && parts[0].Equals("format", StringComparison.OrdinalIgnoreCase))
            .Select(parts => Uri.UnescapeDataString(parts[1]))
            .FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(format) &&
            new[] { "jpg", "jpeg", "png", "webp", "avif" }.Contains(format, StringComparer.OrdinalIgnoreCase))
            extension = "." + (format.Equals("jpeg", StringComparison.OrdinalIgnoreCase) ? "jpg" : format);
        else
        {
            var pathExtension = Path.GetExtension(uri.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(pathExtension))
                extension = NormalizeExtension(pathExtension);
        }

        var builder = new UriBuilder(uri);
        builder.Query = string.Join("&", query.Append("name=large"));
        fileUrl = builder.Uri.AbsoluteUri;
        builder.Query = string.Join("&", query.Append("name=small"));
        previewUrl = builder.Uri.AbsoluteUri;
        return true;
    }

    private static long CreateStableMediaId(string tweetId, string mediaKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(tweetId + "\n" + mediaKey));
        var value = BinaryPrimitives.ReadInt64LittleEndian(hash.AsSpan(0, sizeof(long))) & long.MaxValue;
        return value == 0 ? 1 : value;
    }

    private static void ValidateMediaUri(Uri mediaUri)
    {
        if (!mediaUri.IsAbsoluteUri ||
            mediaUri.Scheme != Uri.UriSchemeHttps ||
            !mediaUri.Host.Equals("pbs.twimg.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only HTTPS pbs.twimg.com media URLs are allowed.");
    }

    private static string NormalizeExtension(string? value)
    {
        var extension = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (extension.Length == 0)
            return ".jpg";
        return extension.StartsWith('.') ? extension : "." + extension;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed class ResponseOwnedStream(Stream stream, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => stream.CanSeek;
        public override bool CanWrite => false;
        public override long Length => stream.Length;
        public override long Position { get => stream.Position; set => throw new NotSupportedException(); }
        public override void Flush() => stream.Flush();
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            stream.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => stream.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                stream.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await stream.DisposeAsync();
            response.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
