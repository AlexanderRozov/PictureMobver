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

internal sealed class XBrowserSession : IDisposable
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


}
