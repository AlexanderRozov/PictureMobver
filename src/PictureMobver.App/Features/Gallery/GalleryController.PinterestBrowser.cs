using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Text.Json;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private readonly SemaphoreSlim _pinterestBatchGate = new(1, 1);
    private bool _pinterestCollectionRunning;

    private const string PinterestCaptureScript = """
        (() => {
            const seen = window.__pictureMobverPinterestSeen || (window.__pictureMobverPinterestSeen = new Set());
            const captured = [];
            const mediaRank = url => /\/originals\//i.test(url) ? 10000 : Number(url.match(/\/(\d+)x\//i)?.[1] || 0);
            const anchors = Array.from(document.querySelectorAll('a[href*="/pin/"]'));
            for (const anchor of anchors) {
                const href = anchor.href || '';
                const match = href.match(/\/pin\/(\d+)/);
                if (!match || seen.has(match[1])) continue;
                const images = Array.from(anchor.querySelectorAll('img'));
                const mediaUrls = Array.from(new Set(images.flatMap(image =>
                    [image.currentSrc, image.src, image.getAttribute('srcset') || '']
                        .flatMap(value => value.split(',').map(part => part.trim().split(/\s+/)[0]))
                        .filter(url => url && /^https:\/\/i\.pinimg\.com\//i.test(url)))))
                    .sort((a, b) => mediaRank(b) - mediaRank(a));
                if (!mediaUrls.length) continue;
                seen.add(match[1]);
                captured.push({
                    pinId: match[1],
                    postUrl: href,
                    title: anchor.querySelector('[title]')?.getAttribute('title') || '',
                    description: images[0]?.alt || '',
                    mediaUrls
                });
            }
            if (captured.length && window.chrome?.webview?.postMessage)
                window.chrome.webview.postMessage(JSON.stringify(captured));
        })();
        """;

    private const string PinterestCollectorScript = """
        (() => {
            window.__pictureMobverPinterestStop?.();
            const scan = () => {
                const seen = window.__pictureMobverPinterestSeen || (window.__pictureMobverPinterestSeen = new Set());
                const captured = [];
                const mediaRank = url => /\/originals\//i.test(url) ? 10000 : Number(url.match(/\/(\d+)x\//i)?.[1] || 0);
                for (const anchor of document.querySelectorAll('a[href*="/pin/"]')) {
                    const match = (anchor.href || '').match(/\/pin\/(\d+)/);
                    if (!match || seen.has(match[1])) continue;
                    const images = Array.from(anchor.querySelectorAll('img'));
                    const mediaUrls = Array.from(new Set(images.flatMap(image =>
                        [image.currentSrc, image.src, image.getAttribute('srcset') || '']
                            .flatMap(value => value.split(',').map(part => part.trim().split(/\s+/)[0]))
                            .filter(url => url && /^https:\/\/i\.pinimg\.com\//i.test(url)))))
                        .sort((a, b) => mediaRank(b) - mediaRank(a));
                    if (!mediaUrls.length) continue;
                    seen.add(match[1]);
                    captured.push({ pinId: match[1], postUrl: anchor.href,
                        title: anchor.querySelector('[title]')?.getAttribute('title') || '',
                        description: images[0]?.alt || '', mediaUrls });
                }
                if (captured.length && window.chrome?.webview?.postMessage) {
                    window.chrome.webview.postMessage(JSON.stringify(captured));
                    return captured.length;
                }
                return 0;
            };
            let idleAtBottom = 0;
            let waitingForHost = false;
            let stopped = false;
            const interval = Math.max(500, Math.min(5000, Number(window.__pictureMobverPinterestInterval) || 1500));
            let timer = null;
            const step = () => {
                if (stopped || waitingForHost) return;
                if (scan() > 0) {
                    waitingForHost = true;
                    return;
                }
                const atBottom = window.scrollY + window.innerHeight >= document.documentElement.scrollHeight - 8;
                idleAtBottom = atBottom ? idleAtBottom + 1 : 0;
                if (idleAtBottom >= 8) {
                    window.chrome?.webview?.postMessage(JSON.stringify({ type: 'collector-finished' }));
                    window.__pictureMobverPinterestStop?.();
                    return;
                }
                window.scrollBy(0, Math.round(window.innerHeight * 0.65));
                timer = setTimeout(step, interval);
            };
            window.__pictureMobverPinterestStop = () => {
                stopped = true;
                if (timer) clearTimeout(timer);
                timer = null;
            };
            window.__pictureMobverPinterestContinue = () => {
                if (stopped || !waitingForHost) return;
                waitingForHost = false;
                step();
            };
            window.__pictureMobverPinterestStart = value => {
                window.__pictureMobverPinterestStop?.();
                window.__pictureMobverPinterestInterval = value;
                idleAtBottom = 0;
                waitingForHost = false;
                stopped = false;
                step();
            };
            window.__pictureMobverPinterestStart(window.__pictureMobverPinterestInterval || 1500);
        })();
        """;

    private void ConfigurePinterestBrowser()
    {
        _view.PinterestBrowserWebView.EnvironmentRequested += (_, args) =>
        {
            if (args is WindowsWebView2EnvironmentRequestedEventArgs webView2)
            {
                webView2.ProfileName = "PictureMobverPinterest";
                webView2.UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PictureMobver", "PinterestWebView2");
                webView2.Language = "en-US";
            }
        };

        _view.PinterestBrowserWebView.NavigationCompleted += (_, args) =>
        {
            _view.PinterestBrowserStatusLabel.Text = args.IsSuccess
                ? "Pinterest page loaded. Sign in if needed, open a board or feed, then capture Pins."
                : "Pinterest navigation failed. Check the WebView2 Runtime and network connection.";
        };

        _view.PinterestBrowserWebView.WebMessageReceived += async (_, args) =>
        {
            try
            {
                using var payload = JsonDocument.Parse(args.Body);
                if (payload.RootElement.ValueKind == JsonValueKind.Object &&
                    payload.RootElement.TryGetProperty("type", out var type) &&
                    type.GetString() == "collector-finished")
                {
                    _pinterestCollectionRunning = false;
                    Dispatcher.UIThread.Post(() =>
                    {
                        _view.PinterestBrowserStartButton.IsEnabled = true;
                        _view.PinterestBrowserStopButton.IsEnabled = false;
                        _view.PinterestBrowserStatusLabel.Text = "Reached the end of the currently loaded Pinterest feed.";
                    });
                    return;
                }

                var added = _pinterestWebViewProvider.PublishCapturedPins(args.Body);
                await QueuePendingPinterestMediaAsync();
                if (_pinterestCollectionRunning)
                    await _view.PinterestBrowserWebView.InvokeScript("window.__pictureMobverPinterestContinue?.();");
                Dispatcher.UIThread.Post(() =>
                {
                    RefreshPinterestCaptureStats();
                    _view.PinterestBrowserStatusLabel.Text = string.IsNullOrWhiteSpace(_galleryDestination)
                        ? $"Found {added:N0} new image(s). Choose a download folder to start downloads."
                        : $"Processed {added:N0} new image(s).";
                });
            }
            catch (Exception ex)
            {
                _pinterestCollectionRunning = false;
                Dispatcher.UIThread.Post(() =>
                {
                    _view.PinterestBrowserStartButton.IsEnabled = true;
                    _view.PinterestBrowserStopButton.IsEnabled = false;
                    _view.PinterestBrowserStatusLabel.Text = $"Pinterest capture failed: {ex.Message}";
                });
            }
        };

        _view.PinterestBrowserOpenButton.Click += (_, _) => NavigatePinterestBrowser();
        _view.PinterestBrowserAddressBox.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter) { args.Handled = true; NavigatePinterestBrowser(); }
        };
        _view.PinterestBrowserCaptureButton.Click += async (_, _) =>
        {
            try
            {
                if (_view.PinterestBrowserWebView.Source is null)
                {
                    _view.PinterestBrowserStatusLabel.Text = "Open Pinterest first.";
                    return;
                }
                await _view.PinterestBrowserWebView.InvokeScript(PinterestCaptureScript);
                _view.PinterestBrowserStatusLabel.Text = "Scanning visible Pins…";
            }
            catch (Exception ex) { _view.PinterestBrowserStatusLabel.Text = $"Pinterest capture failed: {ex.Message}"; }
        };
        _view.PinterestBrowserDestinationButton.Click += async (_, _) =>
        {
            await ChooseGalleryDestinationAsync();
            _view.PinterestBrowserDestinationLabel.Text = _galleryDestination ?? "No download folder selected";
            await QueuePendingPinterestMediaAsync();
        };
        _view.PinterestBrowserStartButton.Click += async (_, _) =>
        {
            if (_view.PinterestBrowserWebView.Source is null)
            {
                _view.PinterestBrowserStatusLabel.Text = "Open Pinterest first.";
                return;
            }
            if (string.IsNullOrWhiteSpace(_galleryDestination))
            {
                _view.PinterestBrowserStatusLabel.Text = "Choose a download folder before starting automatic collection.";
                return;
            }
            _pinterestCollectionRunning = true;
            _view.PinterestBrowserStartButton.IsEnabled = false;
            _view.PinterestBrowserStopButton.IsEnabled = true;
            var interval = Math.Max(500, (int)(_view.PinterestScrollSpeedSlider.Value * 1000));
            try
            {
                await _view.PinterestBrowserWebView.InvokeScript(
                    $"window.__pictureMobverPinterestInterval = {interval};\n" + PinterestCollectorScript);
                _view.PinterestBrowserStatusLabel.Text = "Automatically collecting Pins while scrolling…";
            }
            catch (Exception ex)
            {
                _pinterestCollectionRunning = false;
                _view.PinterestBrowserStartButton.IsEnabled = true;
                _view.PinterestBrowserStopButton.IsEnabled = false;
                _view.PinterestBrowserStatusLabel.Text = $"Could not start Pinterest collection: {ex.Message}";
            }
        };
        _view.PinterestBrowserStopButton.Click += async (_, _) =>
        {
            _pinterestCollectionRunning = false;
            await _view.PinterestBrowserWebView.InvokeScript("window.__pictureMobverPinterestStop?.();");
            _view.PinterestBrowserStartButton.IsEnabled = true;
            _view.PinterestBrowserStopButton.IsEnabled = false;
            _view.PinterestBrowserStatusLabel.Text = "Pinterest collection stopped.";
        };
        _view.PinterestScrollSpeedSlider.ValueChanged += (_, args) =>
            _view.PinterestScrollSpeedLabel.Text = $"{args.NewValue:0.0} s";
    }

    private void NavigatePinterestBrowser()
    {
        var value = _view.PinterestBrowserAddressBox.Text?.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("pinterest.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".pinterest.com", StringComparison.OrdinalIgnoreCase)))
        {
            _view.PinterestBrowserStatusLabel.Text = "Only HTTPS pages on pinterest.com are allowed.";
            return;
        }
        _view.PinterestBrowserWebView.Source = uri;
        _view.PinterestBrowserStatusLabel.Text = $"Opening {uri.Host}…";
    }

    private async Task QueuePendingPinterestMediaAsync()
    {
        if (string.IsNullOrWhiteSpace(_galleryDestination))
        {
            RefreshPinterestCaptureStats();
            return;
        }
        await _pinterestBatchGate.WaitAsync();
        try
        {
            await _galleryQueueInitialization;
            var pending = _pinterestWebViewProvider.DrainPendingDownloadPosts();
            if (pending.Count > 0)
            {
                var queued = await _galleryQueueViewModel.EnqueueAsync(pending, _galleryDestination);
                if (queued > 0)
                    await ProcessPinterestBatchDownloadsAsync();
            }
            RefreshPinterestCaptureStats();
        }
        catch (Exception ex)
        {
            _view.PinterestBrowserStatusLabel.Text = $"Could not enqueue Pinterest media: {ex.Message}";
        }
        finally
        {
            _pinterestBatchGate.Release();
        }
    }

    private async Task ProcessPinterestBatchDownloadsAsync()
    {
        try
        {
            await _galleryQueueViewModel.ProcessPendingAsync(_pinterestWebViewProvider);
            RefreshPinterestCaptureStats();
        }
        catch (Exception ex)
        {
            _view.PinterestBrowserStatusLabel.Text = $"Pinterest download batch failed: {ex.Message}";
        }
    }

    private void RefreshPinterestCaptureStats()
    {
        var counts = _galleryQueueViewModel.GetStatusCounts("pinterest-webview");
        var total = counts.Pending + counts.Downloading + counts.Completed + counts.Failed + counts.Unavailable;
        _view.PinterestCaptureStatsLabel.Text =
            $"Pins: {_pinterestWebViewProvider.CapturedPinCount:N0} · Images: {_pinterestWebViewProvider.CapturedImageCount:N0} · Queue: {total:N0} · Pending: {counts.Pending:N0} · Downloaded: {counts.Completed:N0} · Failed: {counts.Failed:N0}";
    }
}
