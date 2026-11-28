using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// Danbooru API adapter. Other booru engines should get dedicated adapters when their
/// response fields, pagination or authentication differ.
/// </summary>
public sealed class DanbooruGalleryProvider : IGallerySourceProvider, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly Uri _baseUri;

    public DanbooruGalleryProvider(HttpClient? httpClient = null, string baseUrl = "https://danbooru.donmai.us")
    {
        _baseUri = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        if (_baseUri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Gallery source must use HTTPS.", nameof(baseUrl));

        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PictureMobver/0.1 (gallery browser)");
    }

    public string SourceId => "danbooru";
    public string DisplayName => "Danbooru";

    public async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 200);
        var query = $"posts.json?limit={limit}&page={page}&tags={Uri.EscapeDataString(request.Tags ?? string.Empty)}";
        using var response = await _httpClient.GetAsync(new Uri(_baseUri, query), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Danbooru returned an unexpected posts response.");

        var posts = new List<GalleryPost>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var post = ParsePost(element);
            if (post is not null) posts.Add(post);
        }

        return new GallerySearchPage(posts, page, posts.Count == limit);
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
            return new ResponseOwnedStream(stream, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var extension = NormalizeExtension(post.FileExtension);
        var safeName = $"danbooru_{post.Id}{extension}";
        var destination = Path.Combine(destinationDirectory, safeName);
        if (File.Exists(destination)) return destination;

        var tempPath = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using var source = await OpenReadAsync(new Uri(post.FileUrl), cancellationToken);
            await using (var target = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, 128 * 1024, cancellationToken);
                await target.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(destination))
            {
                File.Delete(tempPath);
                return destination;
            }
            File.Move(tempPath, destination);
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
        var fileUrl = GetString(element, "file_url");
        if (id is null || string.IsNullOrWhiteSpace(fileUrl)) return null;

        var absoluteFileUrl = ResolveMediaUrl(fileUrl);
        if (absoluteFileUrl is null) return null;

        var preview = GetString(element, "large_file_url") ?? GetString(element, "preview_file_url") ?? fileUrl;
        var previewUrl = ResolveMediaUrl(preview) ?? absoluteFileUrl;
        var tags = GetString(element, "tag_string")?
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        var extension = Path.GetExtension(absoluteFileUrl.AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";

        return new GalleryPost(
            SourceId,
            id.Value,
            previewUrl?.AbsoluteUri ?? absoluteFileUrl.AbsoluteUri,
            absoluteFileUrl.AbsoluteUri,
            tags,
            GetInt32(element, "image_width"),
            GetInt32(element, "image_height"),
            GetInt64(element, "file_size"),
            GetString(element, "rating"),
            NormalizeExtension(extension));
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
