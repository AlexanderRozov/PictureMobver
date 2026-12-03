using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PictureMobver.Infrastructure.Sources;

/// <summary>
/// Reads image posts from an authenticated X timeline using a dedicated external Chromium profile.
/// Authentication remains inside the browser; PictureMobver never reads or exports browser cookies.
/// </summary>
public sealed class XBrowserGalleryProvider : IGallerySourceProvider, IDisposable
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

    private sealed class ResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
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

    private sealed class XBrowserSession : IDisposable
    {
        private static readonly string CollectExpression = """
            (() => {
              const articles = [...document.querySelectorAll('article')]
                .filter(article => !article.parentElement?.closest('article'));
              return articles.map(article => {
                const status = [...article.querySelectorAll('a[href*="/status/"]')]
                  .map(link => link.href || link.getAttribute('href') || '')
                  .find(href => /\/status\/\d+/.test(href));
                const id = status?.match(/\/status\/(\d+)/)?.[1] || '';
                if (!id) return null;
                const userNode = article.querySelector('[data-testid="User-Name"]');
                const handle = userNode?.innerText?.match(/@[A-Za-z0-9_]+/)?.[0] || '';
                const text = article.querySelector('[data-testid="tweetText"]')?.innerText || '';
                const date = article.querySelector('time[datetime]')?.getAttribute('datetime') || '';
                const images = [...article.querySelectorAll('img')]
                  .filter(img => img.closest('article') === article)
                  .map(img => img.currentSrc || img.src || img.getAttribute('src') || '')
                  .filter(src => src.includes('pbs.twimg.com/media/'));
                return { id, author: handle, text, date, postUrl: status || '', images };
              }).filter(Boolean);
            })()
            """;

        private readonly HttpClient _debugHttp = new() { Timeout = TimeSpan.FromSeconds(3) };
        private ClientWebSocket? _socket;
        private Process? _process;
        private bool _ownsProcess;
        private int _commandId;
        private readonly SemaphoreSlim _commandGate = new(1, 1);

        public async Task<IReadOnlyList<XTweet>> ScanAsync(
            string profileUrl, int maximumTweets, CancellationToken cancellationToken)
        {
            await EnsureConnectedAsync(profileUrl, cancellationToken);
            await EvaluateAsync("location.href = " + EncodeJavaScriptString(profileUrl), cancellationToken);

            var readyDeadline = DateTimeOffset.UtcNow.AddMinutes(2);
            var feedReady = false;
            while (DateTimeOffset.UtcNow < readyDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = await EvaluateAsync(
                    "({host:location.hostname, ready:document.readyState, articles:document.querySelectorAll('article').length})",
                    cancellationToken);
                if (state.TryGetProperty("host", out var host) &&
                    (host.GetString()?.EndsWith("x.com", StringComparison.OrdinalIgnoreCase) == true ||
                     host.GetString()?.EndsWith("twitter.com", StringComparison.OrdinalIgnoreCase) == true) &&
                    state.TryGetProperty("articles", out var count) && count.GetInt32() > 0)
                {
                    feedReady = true;
                    break;
                }
                await Task.Delay(750, cancellationToken);
            }

            if (!feedReady)
                throw new InvalidOperationException(
                    "X did not show a post feed. Sign in in the opened browser, then retry; protected or unavailable profiles cannot be scanned.");

            var tweets = new Dictionary<string, XTweet>(StringComparer.Ordinal);
            var stagnantRounds = 0;
            var maxScrolls = 240;

            for (var attempt = 0; attempt < maxScrolls && tweets.Count < maximumTweets; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var raw = await EvaluateAsync(CollectExpression, cancellationToken);
                if (raw.ValueKind == JsonValueKind.Array)
                {
                    foreach (var element in raw.EnumerateArray())
                    {
                        var tweet = ReadTweet(element);
                        if (tweet is null || string.IsNullOrWhiteSpace(tweet.Id)) continue;
                        if (!tweets.TryAdd(tweet.Id, tweet)) continue;
                    }
                }

                if (tweets.Count >= maximumTweets) break;
                var before = tweets.Count;
                await EvaluateAsync(
                    "(() => { const first = document.querySelector('article'); let scroller = document.scrollingElement || document.documentElement; for (let node = first?.parentElement; node && node !== document.body; node = node.parentElement) { const style = getComputedStyle(node); if ((style.overflowY === 'auto' || style.overflowY === 'scroll') && node.scrollHeight > node.clientHeight + 80) { scroller = node; break; } } const amount = Math.max(700, Math.floor((scroller === document.scrollingElement ? window.innerHeight : scroller.clientHeight) * 0.9)); if (scroller === document.scrollingElement) window.scrollBy({top:amount,left:0,behavior:'auto'}); else scroller.scrollTop += amount; })()",
                    cancellationToken);
                await Task.Delay(900, cancellationToken);

                var afterRaw = await EvaluateAsync(CollectExpression, cancellationToken);
                if (afterRaw.ValueKind == JsonValueKind.Array)
                {
                    foreach (var element in afterRaw.EnumerateArray())
                    {
                        var tweet = ReadTweet(element);
                        if (tweet is not null && !string.IsNullOrWhiteSpace(tweet.Id))
                            tweets.TryAdd(tweet.Id, tweet);
                    }
                }

                if (tweets.Count == before) stagnantRounds++;
                else stagnantRounds = 0;
                if (stagnantRounds >= 12) break;
            }

            if (tweets.Count == 0)
                throw new InvalidOperationException(
                    "No X posts were found. Check that you are signed in and that the profile is accessible in the opened browser.");

            return tweets.Values.Take(maximumTweets).ToArray();
        }

        private async Task EnsureConnectedAsync(string initialUrl, CancellationToken cancellationToken)
        {
            if (_socket?.State == WebSocketState.Open) return;

            _socket?.Dispose();
            _socket = null;

            var profileDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PictureMobver", "XBrowserProfile");
            Directory.CreateDirectory(profileDirectory);

            var activePortFile = Path.Combine(profileDirectory, "DevToolsActivePort");
            if (File.Exists(activePortFile))
            {
                try
                {
                    var portText = (await File.ReadAllLinesAsync(activePortFile, cancellationToken)).FirstOrDefault();
                    if (int.TryParse(portText, out var existingPort) &&
                        await TryConnectToExistingBrowserAsync(existingPort, cancellationToken))
                        return;
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException or WebSocketException or JsonException) { }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            }

            if (_process is null || _process.HasExited)
            {
                var executable = FindBrowserExecutable();
                if (executable is null)
                    throw new FileNotFoundException(
                        "Chrome or Opera was not found. Install Chrome/Opera or add its executable path to the browser discovery locations.");

                var start = new ProcessStartInfo(executable) { UseShellExecute = false };
                start.ArgumentList.Add("--remote-debugging-port=0");
                start.ArgumentList.Add("--remote-debugging-address=127.0.0.1");
                start.ArgumentList.Add("--remote-allow-origins=http://localhost");
                start.ArgumentList.Add("--user-data-dir=" + profileDirectory);
                start.ArgumentList.Add("--no-first-run");
                start.ArgumentList.Add("--no-default-browser-check");
                start.ArgumentList.Add("--new-window");
                start.ArgumentList.Add(initialUrl);

                _process = Process.Start(start) ??
                    throw new InvalidOperationException("Could not start the X browser.");
                _ownsProcess = true;
            }

            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_process?.HasExited == true)
                    throw new InvalidOperationException("The X browser closed during startup.");

                try
                {
                    if (File.Exists(activePortFile))
                    {
                        var portText = (await File.ReadAllLinesAsync(activePortFile, cancellationToken)).FirstOrDefault();
                        if (int.TryParse(portText, out var port) &&
                            await TryConnectToExistingBrowserAsync(port, cancellationToken))
                            return;
                    }
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException or WebSocketException or JsonException) { }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }

                await Task.Delay(250, cancellationToken);
            }

            throw new TimeoutException("Chrome/Opera started, but its local DevTools endpoint did not become available.");
        }

        private async Task<bool> TryConnectToExistingBrowserAsync(int port, CancellationToken cancellationToken)
        {
            var baseUrl = $"http://127.0.0.1:{port}";
            using var versionResponse = await _debugHttp.GetAsync(baseUrl + "/json/version", cancellationToken);
            if (!versionResponse.IsSuccessStatusCode) return false;

            using var version = JsonDocument.Parse(await versionResponse.Content.ReadAsStringAsync(cancellationToken));
            if (!version.RootElement.TryGetProperty("webSocketDebuggerUrl", out var browserSocket))
                return false;

            using var targetsResponse = await _debugHttp.GetAsync(baseUrl + "/json/list", cancellationToken);
            using var targets = JsonDocument.Parse(await targetsResponse.Content.ReadAsStringAsync(cancellationToken));
            var pageTargets = targets.RootElement.EnumerateArray()
                .Where(item => item.TryGetProperty("type", out var type) && type.GetString() == "page" &&
                               item.TryGetProperty("webSocketDebuggerUrl", out _))
                .ToArray();
            if (pageTargets.Length == 0) return false;

            var pageTarget = pageTargets.FirstOrDefault(item =>
                item.TryGetProperty("url", out var url) &&
                (url.GetString()?.Contains("x.com", StringComparison.OrdinalIgnoreCase) == true ||
                 url.GetString()?.Contains("twitter.com", StringComparison.OrdinalIgnoreCase) == true));
            if (pageTarget.ValueKind == JsonValueKind.Undefined)
                pageTarget = pageTargets[0];

            var socketUrl = pageTarget.GetProperty("webSocketDebuggerUrl").GetString();
            if (string.IsNullOrWhiteSpace(socketUrl)) return false;

            var socket = new ClientWebSocket();
            socket.Options.SetRequestHeader("Origin", "http://localhost");
            try
            {
                await socket.ConnectAsync(new Uri(socketUrl), cancellationToken);
                _socket = socket;
                return true;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static string EncodeJavaScriptString(string value)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
                writer.WriteStringValue(value);
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private async Task<JsonElement> EvaluateAsync(string expression, CancellationToken cancellationToken)
        {
            using var response = await SendEvaluateCommandAsync(expression, cancellationToken);
            var result = response.RootElement.GetProperty("result");
            if (result.TryGetProperty("exceptionDetails", out var exception))
                throw new InvalidOperationException(
                    exception.TryGetProperty("text", out var message) ? message.GetString() : "X page script evaluation failed.");

            var remoteObject = result.GetProperty("result");
            return remoteObject.TryGetProperty("value", out var value) ? value.Clone() : default;
        }

        private async Task<JsonDocument> SendEvaluateCommandAsync(
            string expression, CancellationToken cancellationToken)
        {
            await _commandGate.WaitAsync(cancellationToken);
            try
            {
                if (_socket?.State != WebSocketState.Open)
                    throw new IOException("The X browser debugging connection is not open.");

                var id = Interlocked.Increment(ref _commandId);
                using var payloadStream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(payloadStream))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("id", id);
                    writer.WriteString("method", "Runtime.evaluate");
                    writer.WritePropertyName("params");
                    writer.WriteStartObject();
                    writer.WriteString("expression", expression);
                    writer.WriteBoolean("returnByValue", true);
                    writer.WriteBoolean("awaitPromise", true);
                    writer.WriteBoolean("userGesture", true);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                await _socket.SendAsync(payloadStream.ToArray().AsMemory(),
                    WebSocketMessageType.Text, true, cancellationToken);

                var buffer = new byte[32 * 1024];
                while (true)
                {
                    using var message = new MemoryStream();
                    ValueWebSocketReceiveResult receive;
                    do
                    {
                        receive = await _socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
                        if (receive.MessageType == WebSocketMessageType.Close)
                            throw new IOException("The X browser closed its debugging connection.");
                        message.Write(buffer, 0, receive.Count);
                    } while (!receive.EndOfMessage);

                    using var document = JsonDocument.Parse(message.ToArray());
                    if (!document.RootElement.TryGetProperty("id", out var responseId) ||
                        responseId.GetInt32() != id)
                        continue;

                    if (document.RootElement.TryGetProperty("error", out var error))
                        throw new InvalidOperationException("Chrome DevTools error: " + error);
                    return JsonDocument.Parse(document.RootElement.GetRawText());
                }
            }
            catch (WebSocketException ex)
            {
                _socket?.Dispose();
                _socket = null;
                throw new IOException("The X browser debugging connection was interrupted.", ex);
            }
            finally
            {
                _commandGate.Release();
            }
        }

        private static XTweet? ReadTweet(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object) return null;

            static string ReadText(JsonElement source, string property) =>
                source.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? string.Empty
                    : string.Empty;

            var images = new List<string>();
            if (element.TryGetProperty("images", out var imageArray) &&
                imageArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var image in imageArray.EnumerateArray())
                    if (image.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(image.GetString()))
                        images.Add(image.GetString()!);
            }

            return new XTweet
            {
                Id = ReadText(element, "id"),
                Author = ReadText(element, "author"),
                Text = ReadText(element, "text"),
                Date = ReadText(element, "date"),
                PostUrl = ReadText(element, "postUrl"),
                Images = images
            };
        }

        private static string? FindBrowserExecutable()
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Opera", "opera.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Opera", "opera.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Opera GX", "opera.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Opera GX", "opera.exe")
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public void Dispose()
        {
            _socket?.Dispose();
            _debugHttp.Dispose();
            if (_ownsProcess && _process is { HasExited: false })
            {
                try
                {
                    if (!_process.CloseMainWindow() || !_process.WaitForExit(2500))
                        _process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            _process?.Dispose();
        }

        private sealed record XTweet
        {
            public string Id { get; init; } = string.Empty;
            public string Author { get; init; } = string.Empty;
            public string Text { get; init; } = string.Empty;
            public string Date { get; init; } = string.Empty;
            public string PostUrl { get; init; } = string.Empty;
            public List<string> Images { get; init; } = [];
        }
    }
}
