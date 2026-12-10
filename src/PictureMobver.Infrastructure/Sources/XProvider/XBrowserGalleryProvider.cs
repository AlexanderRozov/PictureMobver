using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PictureMobver.Infrastructure.Sources.XProvider;

/// <summary>
/// Reads image posts from an authenticated X timeline using a dedicated external Chromium profile.
/// Authentication remains inside the browser; PictureMobver never reads or exports browser cookies.
/// </summary>
public sealed class XBrowserGalleryProvider : IGallerySourceProvider, IViewerMediaProvider, IDisposable
{
    private const int MaximumTweetsPerScan = 1_000;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly HttpClient _mediaClient = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 6,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromMinutes(3) };
    private readonly XBrowserSession _browser = new();
    private string? _cachedQuery;
    private IReadOnlyList<GalleryPost> _cachedPosts = [];
    private DateTimeOffset _cacheCreatedAt;

    public string SourceId => "x";
    public string DisplayName => "X / Twitter";

    public async Task<GallerySearchPage> SearchAsync(
        GallerySearchRequest request, CancellationToken cancellationToken = default)
    {
        var profileUrl = NormalizeProfileUrl(request.Tags);
        await _scanGate.WaitAsync(cancellationToken);
        try
        {
            if (!string.Equals(_cachedQuery, profileUrl, StringComparison.OrdinalIgnoreCase) ||
                DateTimeOffset.UtcNow - _cacheCreatedAt > CacheLifetime)
            {
                var tweets = await _browser.ScanAsync(profileUrl, MaximumTweetsPerScan, cancellationToken);
                var posts = new List<GalleryPost>();
                var seenMedia = new HashSet<string>(StringComparer.Ordinal);

                foreach (var tweet in tweets)
                {
                    foreach (var image in tweet.Images)
                    {
                        var mediaKey = GetMediaKey(image);
                        if (mediaKey is null || !seenMedia.Add(mediaKey)) continue;

                        var fileUrl = SetImageName(image, "large");
                        var previewUrl = SetImageName(image, "small");
                        var extension = GetImageExtension(fileUrl);
                        var id = CreateStableId(tweet.Id, mediaKey);
                        var author = string.IsNullOrWhiteSpace(tweet.Author) ? "X" : tweet.Author;

                        posts.Add(new GalleryPost(
                            SourceId, id, previewUrl, fileUrl,
                            [author, $"post:{tweet.Id}"],
                            null, null, null, null, extension)
                        {
                            SourcePostUrl = tweet.PostUrl,
                            SourceAuthor = author,
                            SourceText = tweet.Text,
                            MediaKey = mediaKey
                        });
                    }
                }

                _cachedQuery = profileUrl;
                _cachedPosts = posts;
                _cacheCreatedAt = DateTimeOffset.UtcNow;
            }

            var pageSize = Math.Clamp(request.PageSize, 1, 200);
            var pageNumber = Math.Max(1, request.Page);
            var skip = checked((pageNumber - 1) * pageSize);
            var pagePosts = _cachedPosts.Skip(skip).Take(pageSize).ToArray();
            var hasMore = skip + pagePosts.Length < _cachedPosts.Count;

            return new GallerySearchPage(
                pagePosts, pageNumber, hasMore, _cachedPosts.Count,
                IsTotalCountExact: true,
                TotalPages: Math.Max(1, (int)Math.Ceiling(_cachedPosts.Count / (double)pageSize)));
        }
        finally
        {
            _scanGate.Release();
        }
    }

    public Task<IReadOnlyList<string>> SuggestTagsAsync(
        string prefix, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<string>>([]);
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
                "X posts expose exactly one viewer image.");
        if (!Uri.TryCreate(post.FileUrl, UriKind.Absolute, out var mediaUri))
            throw new InvalidDataException("X post has an invalid media URL.");
        return OpenReadAsync(mediaUri, cancellationToken);
    }

    public async Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default)
    {
        ValidateMediaUri(mediaUri);
        using var request = CreateMediaRequest(mediaUri);
        var response = await _mediaClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            EnsureImageResponse(response, mediaUri);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new ResponseOwnedStream(stream, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task<string> DownloadAsync(
        GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var extension = NormalizeExtension(post.FileExtension);
        var destination = Path.Combine(destinationDirectory, $"x_{post.Id}{extension}");
        if (File.Exists(destination)) return destination;

        if (!Uri.TryCreate(post.FileUrl, UriKind.Absolute, out var mediaUri))
            throw new InvalidDataException("X post has an invalid media URL.");

        var temporaryPath = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using var source = await OpenReadAsync(mediaUri, cancellationToken);
            await using (var target = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, 128 * 1024, cancellationToken);
                await target.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (new FileInfo(temporaryPath).Length == 0)
                throw new InvalidDataException("X returned an empty media response.");

            if (File.Exists(destination))
            {
                File.Delete(temporaryPath);
                return destination;
            }

            File.Move(temporaryPath, destination);
            return destination;
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    public Task<IReadOnlyList<Uri>> ResolveOriginalMediaUrlsAsync(
        GalleryPost post, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // X's "orig" rendition can return 404 while "large" remains available.
        // The scanner therefore stores the known-good large rendition as the download URL.
        return Task.FromResult<IReadOnlyList<Uri>>([]);
    }

    public void Dispose()
    {
        _browser.Dispose();
        _mediaClient.Dispose();
    }

    private static string NormalizeProfileUrl(string? value)
    {
        var input = value?.Trim() ?? string.Empty;
        if (input.StartsWith('@')) input = input[1..];
        if (!input.Contains("://", StringComparison.Ordinal) &&
            Regex.IsMatch(input, @"^[A-Za-z0-9_]{1,15}$"))
            input = $"https://x.com/{input}/media";

        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("x.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("www.x.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("twitter.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("www.twitter.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                "For X, paste a profile URL (for example https://x.com/username/media) into Advanced query.");

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 ||
            segments[0].Equals("home", StringComparison.OrdinalIgnoreCase) ||
            segments[0].Equals("explore", StringComparison.OrdinalIgnoreCase) ||
            segments[0].Equals("search", StringComparison.OrdinalIgnoreCase) ||
            segments[0].Equals("i", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Enter a public profile URL or an X profile handle, not a generic X page.");

        return uri.AbsoluteUri;
    }

    private static string? GetMediaKey(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !uri.Host.Equals("pbs.twimg.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Contains("/media/", StringComparison.OrdinalIgnoreCase))
            return null;

        var match = Regex.Match(uri.AbsolutePath, @"/media/([^./?]+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string SetImageName(string value, string name)
    {
        var builder = new UriBuilder(value);
        var parameters = builder.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => !Uri.UnescapeDataString(pair[0]).Equals("name", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Length == 2 ? pair[0] + "=" + pair[1] : pair[0])
            .ToList();
        parameters.Add("name=" + name);
        builder.Query = string.Join("&", parameters);
        return builder.Uri.AbsoluteUri;
    }

    private static string GetImageExtension(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            var format = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Split('=', 2))
                .FirstOrDefault(pair => pair.Length == 2 &&
                    Uri.UnescapeDataString(pair[0]).Equals("format", StringComparison.OrdinalIgnoreCase));
            var extension = format is { Length: 2 }
                ? Uri.UnescapeDataString(format[1]).TrimStart('.').ToLowerInvariant()
                : Path.GetExtension(uri.AbsolutePath).TrimStart('.').ToLowerInvariant();
            if (extension == "jpeg") extension = "jpg";
            if (extension is "jpg" or "png" or "gif" or "webp" or "avif")
                return "." + extension;
        }
        return ".jpg";
    }

    private static long CreateStableId(string tweetId, string mediaKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(tweetId + "|" + mediaKey));
        var value = BitConverter.ToInt64(hash, 0) & long.MaxValue;
        return value == 0 ? 1 : value;
    }

    private static string NormalizeExtension(string? value)
    {
        var extension = value?.Trim().ToLowerInvariant() ?? ".jpg";
        if (!extension.StartsWith('.')) extension = "." + extension;
        return extension.Length is >= 2 and <= 8 &&
               extension[1..].All(char.IsAsciiLetterOrDigit) ? extension : ".jpg";
    }

    private static void ValidateMediaUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("pbs.twimg.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Contains("/media/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only X image CDN URLs are allowed.");
    }

    private static HttpRequestMessage CreateMediaRequest(Uri uri)
    {
        ValidateMediaUri(uri);
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36");
        request.Headers.Referrer = new Uri("https://x.com/");
        request.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        return request;
    }

    private static void EnsureImageResponse(HttpResponseMessage response, Uri uri)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"X media request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
                null, response.StatusCode);

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"X media host returned '{mediaType ?? "unknown content"}' for {uri.Host}, not an image.");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }


}
