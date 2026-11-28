using System.Net;
using System.Text.Json;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>Common HTTP and media handling for booru APIs with provider-specific JSON contracts.</summary>
public abstract class BooruGalleryProviderBase : IGalleryProgressSourceProvider, IDisposable
{
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    protected readonly Uri BaseUri;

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
            MaxConnectionsPerServer = 4,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = TimeSpan.FromSeconds(45) };
        if (_client.DefaultRequestHeaders.UserAgent.Count == 0)
            _client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "PictureMobver/0.2 (https://github.com/AlexanderRozov/PictureMobver)");
    }

    public string SourceId { get; }
    public string DisplayName { get; }

    public abstract Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default);
    public abstract Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default);

    protected async Task<JsonDocument> GetJsonAsync(string relativeUrl, CancellationToken cancellationToken)
    {
        using var response = await _client.GetAsync(new Uri(BaseUri, relativeUrl),
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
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
        var ext = (extension ?? Path.GetExtension(file.AbsolutePath)).ToLowerInvariant();
        if (ext.Length is < 2 or > 8 || ext.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '.'))
            ext = ".jpg";
        return new GalleryPost(SourceId, id.Value, preview.AbsoluteUri, file.AbsoluteUri,
            tags, width, height, size, rating, ext);
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        if (!mediaUri.IsAbsoluteUri || mediaUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Only HTTPS media URLs are allowed.");
        var response = await _client.GetAsync(mediaUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            response.EnsureSuccessStatusCode();
            return new OwnedResponseStream(await response.Content.ReadAsStreamAsync(cancellationToken), response);
        }
        catch { response.Dispose(); throw; }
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
        var extension = post.FileExtension is { Length: > 1 and <= 8 } ? post.FileExtension : ".jpg";
        var destination = Path.Combine(destinationDirectory, $"{SourceId}_{post.Id}{extension}");
        if (File.Exists(destination)) return destination;
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        var started = System.Diagnostics.Stopwatch.StartNew();
        long received = 0;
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
                    var seconds = Math.Max(started.Elapsed.TotalSeconds, 0.001);
                    progress?.Report(new GalleryDownloadProgress(received, post.FileSize, received / seconds, SourceId, post.Id));
                }
                await target.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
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

    public void Dispose() { if (_ownsClient) _client.Dispose(); }

    private sealed class OwnedResponseStream(Stream inner, HttpResponseMessage response) : Stream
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

/// <summary>Gelbooru DAPI JSON provider.</summary>
public sealed class GelbooruGalleryProvider(HttpClient? client = null)
    : BooruGalleryProviderBase("gelbooru", "Gelbooru", "https://gelbooru.com", client)
{
    public override async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 100);
        var url = $"index.php?page=dapi&s=post&q=index&json=1&limit={limit}&pid={page - 1}&tags={Uri.EscapeDataString(request.Tags ?? string.Empty)}";
        using var json = await GetJsonAsync(url, cancellationToken);
        var root = json.RootElement;
        var postsElement = root.ValueKind == JsonValueKind.Array ? root :
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty("post", out var posts) ? posts : default;
        if (postsElement.ValueKind != JsonValueKind.Array)
            return new GallerySearchPage([], page, false);

        var results = new List<GalleryPost>();
        foreach (var item in postsElement.EnumerateArray())
        {
            var post = CreatePost(Number(item, "id"), String(item, "file_url"),
                String(item, "preview_url") ?? String(item, "sample_url"),
                SplitTags(String(item, "tags")),
                (int?)Number(item, "width"), (int?)Number(item, "height"),
                Number(item, "file_size"), String(item, "rating"), String(item, "image") is { } image ? Path.GetExtension(image) : null);
            if (post is not null) results.Add(post);
        }
        return new GallerySearchPage(results, page, results.Count == limit);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2) return [];
        var url = $"index.php?page=dapi&s=tag&q=index&json=1&limit=12&name_pattern={Uri.EscapeDataString(prefix + "%")}";
        using var json = await GetJsonAsync(url, cancellationToken);
        var root = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement :
            json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("tag", out var tags) ? tags : default;
        if (root.ValueKind != JsonValueKind.Array) return [];
        return root.EnumerateArray().Select(x => String(x, "name"))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray()!;
    }
}

/// <summary>e621 API provider. e621 requires a descriptive User-Agent and has stricter request limits.</summary>
public sealed class E621GalleryProvider(HttpClient? client = null)
    : BooruGalleryProviderBase("e621", "e621", "https://e621.net", client)
{
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private long _lastRequestTimestamp;

    private async Task WaitForRequestSlotAsync(CancellationToken cancellationToken)
    {
        await _requestGate.WaitAsync(cancellationToken);
        try
        {
            var elapsed = _lastRequestTimestamp == 0
                ? TimeSpan.FromSeconds(1)
                : System.Diagnostics.Stopwatch.GetElapsedTime(_lastRequestTimestamp);
            var delay = TimeSpan.FromMilliseconds(550) - elapsed;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
            _lastRequestTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        finally { _requestGate.Release(); }
    }

    public override async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 320);
        var url = $"posts.json?limit={limit}&page={page}&tags={Uri.EscapeDataString(request.Tags ?? string.Empty)}";
        await WaitForRequestSlotAsync(cancellationToken);
        using var json = await GetJsonAsync(url, cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("posts", out var posts) || posts.ValueKind != JsonValueKind.Array)
            return new GallerySearchPage([], page, false);

        var results = new List<GalleryPost>();
        foreach (var item in posts.EnumerateArray())
        {
            if (!item.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.Object) continue;
            var tags = new List<string>();
            if (item.TryGetProperty("tags", out var tagGroups) && tagGroups.ValueKind == JsonValueKind.Object)
                foreach (var group in tagGroups.EnumerateObject())
                    if (group.Value.ValueKind == JsonValueKind.Array)
                        tags.AddRange(group.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));

            var previewUrl = item.TryGetProperty("preview", out var preview) && preview.ValueKind == JsonValueKind.Object
                ? String(preview, "url") : null;
            var sampleUrl = item.TryGetProperty("sample", out var sample) && sample.ValueKind == JsonValueKind.Object
                ? String(sample, "url") : null;
            var post = CreatePost(Number(item, "id"), String(file, "url"),
                previewUrl ?? sampleUrl,
                tags,
                (int?)Number(file, "width"), (int?)Number(file, "height"),
                Number(file, "size"), String(item, "rating"), String(file, "ext"));
            if (post is not null) results.Add(post);
        }
        return new GallerySearchPage(results, page, results.Count == limit);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2) return [];
        var url = $"tags.json?limit=12&search[name_matches]={Uri.EscapeDataString(prefix + "*")}&search[order]=count";
        await WaitForRequestSlotAsync(cancellationToken);
        using var json = await GetJsonAsync(url, cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Array) return [];
        return json.RootElement.EnumerateArray().Select(x => String(x, "name"))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray()!;
    }
}

/// <summary>yande.re (Moebooru API) gallery provider.</summary>
public sealed class YandereGalleryProvider(HttpClient? client = null)
    : BooruGalleryProviderBase("yandere", "yande.re", "https://yande.re", client)
{
    public override async Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var limit = Math.Clamp(request.PageSize, 1, 100);
        var url = $"post.json?limit={limit}&page={page}&tags={Uri.EscapeDataString(request.Tags ?? string.Empty)}";
        using var json = await GetJsonAsync(url, cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Array)
            return new GallerySearchPage([], page, false);

        var results = new List<GalleryPost>();
        foreach (var item in json.RootElement.EnumerateArray())
        {
            var post = CreatePost(Number(item, "id"), String(item, "file_url"),
                String(item, "preview_url") ?? String(item, "sample_url"),
                SplitTags(String(item, "tags")),
                (int?)Number(item, "width"), (int?)Number(item, "height"),
                Number(item, "file_size"), String(item, "rating"), String(item, "file_ext"));
            if (post is not null) results.Add(post);
        }
        return new GallerySearchPage(results, page, results.Count == limit);
    }

    public override async Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2) return [];
        var url = $"tag.json?limit=12&name={Uri.EscapeDataString(prefix + "*")}";
        using var json = await GetJsonAsync(url, cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Array) return [];
        return json.RootElement.EnumerateArray().Select(x => String(x, "name"))
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray()!;
    }
}
