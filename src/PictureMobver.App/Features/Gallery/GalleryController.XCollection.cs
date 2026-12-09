using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Text.Json;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private const string XBrowserCaptureScript = """
        (() => {
            const seen = window.__pictureMobverSeenPosts || (window.__pictureMobverSeenPosts = new Set());
            const captured = [];
            for (const article of document.querySelectorAll('article')) {
                const anchors = Array.from(article.querySelectorAll('a[href*="/status/"]'))
                    .filter(anchor => anchor.closest('article') === article);
                const statusHref = anchors[0]?.getAttribute('href') || '';
                const statusMatch = statusHref.match(/\/status\/(\d+)/);
                if (!statusMatch || seen.has(statusMatch[1])) continue;

                const isQuoted = !!article.parentElement?.closest('article');
                const userText = article.querySelector('[data-testid="User-Name"]')?.innerText || '';
                const author = userText.match(/@[A-Za-z0-9_]+/)?.[0] || '';
                const text = article.querySelector('[data-testid="tweetText"]')?.innerText || '';
                // X changes its internal test IDs frequently. Scan all images owned by this
                // article instead of relying exclusively on [data-testid="tweetPhoto"].
                const mediaUrls = Array.from(article.querySelectorAll('img'))
                    .filter(image => image.closest('article') === article)
                    .flatMap(image => [image.currentSrc, image.src, image.getAttribute('srcset') || ''])
                    .flatMap(value => value.split(',').map(part => part.trim().split(/\s+/)[0]))
                    .filter(url => url && /^https:\/\/pbs\.twimg\.com\/media\//i.test(url));
                const uniqueMedia = Array.from(new Set(mediaUrls));
                const postUrl = statusHref.startsWith('http') ? statusHref : 'https://x.com' + statusHref;
                seen.add(statusMatch[1]);
                captured.push({ tweetId: statusMatch[1], postUrl, author, text, isQuoted, mediaUrls: uniqueMedia });
            }
            if (captured.length && window.chrome?.webview?.postMessage)
                window.chrome.webview.postMessage(JSON.stringify(captured));
        })();
        """;

    private const string XBrowserBatchCollectorScript = """
        (() => {
            const seen = window.__pictureMobverSeenPosts || (window.__pictureMobverSeenPosts = new Set());
            let pending = [];
            let timer = null;
            let intervalMs = 1500;
            let batchSize = 10;
            let waiting = false;
            let stopped = true;
            let finished = false;
            let finishSent = false;
            let idleAtBottom = 0;

            const send = value => {
                if (window.chrome?.webview?.postMessage)
                    window.chrome.webview.postMessage(JSON.stringify(value));
            };

            const scan = () => {
                let added = 0;
                for (const article of document.querySelectorAll('article')) {
                    const anchors = Array.from(article.querySelectorAll('a[href*="/status/"]'))
                        .filter(anchor => anchor.closest('article') === article);
                    const statusHref = anchors[0]?.getAttribute('href') || '';
                    const match = statusHref.match(/\/status\/(\d+)/);
                    if (!match || seen.has(match[1])) continue;

                    const isQuoted = !!article.parentElement?.closest('article');
                    const userText = article.querySelector('[data-testid="User-Name"]')?.innerText || '';
                    const author = userText.match(/@[A-Za-z0-9_]+/)?.[0] || '';
                    const text = article.querySelector('[data-testid="tweetText"]')?.innerText || '';
                    // X changes its internal test IDs frequently. Scan all images owned by this
                    // article instead of relying exclusively on [data-testid="tweetPhoto"].
                    const mediaUrls = Array.from(article.querySelectorAll('img'))
                        .filter(image => image.closest('article') === article)
                        .flatMap(image => [image.currentSrc, image.src, image.getAttribute('srcset') || ''])
                        .flatMap(value => value.split(',').map(part => part.trim().split(/\s+/)[0]))
                        .filter(url => url && /^https:\/\/pbs\.twimg\.com\/media\//i.test(url));
                    seen.add(match[1]);
                    pending.push({
                        tweetId: match[1],
                        postUrl: statusHref.startsWith('http') ? statusHref : 'https://x.com' + statusHref,
                        author,
                        text,
                        isQuoted,
                        mediaUrls: Array.from(new Set(mediaUrls))
                    });
                    added++;
                }
                return added;
            };

            const notifyFinished = () => {
                if (finishSent) return;
                finishSent = true;
                send({ type: 'collector-finished' });
            };

            const flush = () => {
                if (waiting || pending.length === 0) return false;
                const batch = pending.splice(0, batchSize);
                waiting = true;
                send(batch);
                return true;
            };

            const step = () => {
                if (stopped || waiting || finished) return;
                const added = scan();
                if (pending.length >= batchSize) {
                    flush();
                    return;
                }

                const atBottom = window.scrollY + window.innerHeight >= document.documentElement.scrollHeight - 8;
                idleAtBottom = atBottom && added === 0 ? idleAtBottom + 1 : 0;
                if (idleAtBottom >= 8) {
                    finished = true;
                    if (!flush()) notifyFinished();
                    return;
                }

                window.scrollBy(0, Math.round(window.innerHeight * 0.65));
                timer = setTimeout(step, intervalMs);
            };

            window.__pictureMobverContinue = () => {
                if (stopped || !waiting) return;
                waiting = false;
                if (pending.length >= batchSize || (finished && pending.length > 0)) {
                    flush();
                    return;
                }
                if (finished) {
                    notifyFinished();
                    return;
                }
                step();
            };

            window.__pictureMobverStop = () => {
                stopped = true;
                if (timer) clearTimeout(timer);
                timer = null;
            };

            window.__pictureMobverStart = (interval, size) => {
                window.__pictureMobverStop?.();
                pending = [];
                intervalMs = Math.max(500, Math.min(5000, Number(interval) || 1500));
                batchSize = Math.max(1, Math.min(100, Number(size) || 10));
                waiting = false;
                stopped = false;
                finished = false;
                finishSent = false;
                idleAtBottom = 0;
                step();
            };
        })();
        """;

    private void ConfigureXBrowser()
    {
        _view.XBrowserWebView.EnvironmentRequested += (_, args) =>
        {
            args.EnableDevTools = true;
            if (args is WindowsWebView2EnvironmentRequestedEventArgs webView2)
            {
                webView2.ProfileName = "PictureMobverX";
                webView2.UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PictureMobver",
                    "XWebView2");
                webView2.Language = "en-US";
            }
        };

        _view.XBrowserWebView.NavigationCompleted += (_, args) =>
        {
            _view.XBrowserStatusLabel.Text = args.IsSuccess
                ? "X page loaded. Sign in if needed, scroll the feed, then capture visible posts."
                : "X page navigation failed. Check the WebView2 Runtime and network connection.";
        };

        _view.XBrowserWebView.WebMessageReceived += async (_, args) =>
        {
            try
            {
                XCollectionDiagnostics.Log($"IPC_RECEIVED chars={args.Body.Length}");
                using var payload = JsonDocument.Parse(args.Body);
                if (payload.RootElement.ValueKind == JsonValueKind.Object &&
                    payload.RootElement.TryGetProperty("type", out var messageType) &&
                    messageType.GetString() == "collector-finished")
                {
                    XCollectionDiagnostics.Log("COLLECTOR_FINISHED");
                    _xCollectionRunning = false;
                    Dispatcher.UIThread.Post(() =>
                    {
                        _view.XBrowserStartButton.IsEnabled = true;
                        _view.XBrowserStopButton.IsEnabled = false;
                        _view.XBrowserStatusLabel.Text = "Reached the end of the currently available X timeline.";
                    });
                    return;
                }

                var added = _xProvider.PublishCapturedPosts(args.Body, _view.XIncludeQuotedCheckBox.IsChecked == true);
                XCollectionDiagnostics.Log($"POSTS_PUBLISHED newImages={added} posts={_xProvider.CapturedPostCount} images={_xProvider.CapturedImageCount} includeQuoted={_view.XIncludeQuotedCheckBox.IsChecked == true}");
                await _galleryQueueInitialization;
                var pendingPosts = _xProvider.DrainPendingDownloadPosts();
                XCollectionDiagnostics.Log($"PENDING_DRAINED images={pendingPosts.Count} destinationSelected={!string.IsNullOrWhiteSpace(_galleryDestination)}");
                var queued = 0;
                if (pendingPosts.Count > 0 && !string.IsNullOrWhiteSpace(_galleryDestination))
                {
                    XCollectionDiagnostics.Log($"QUEUE_ENQUEUE_START images={pendingPosts.Count} destination={_galleryDestination}");
                    queued = await _galleryQueueViewModel.EnqueueAsync(pendingPosts, _galleryDestination);
                    XCollectionDiagnostics.Log($"QUEUE_ENQUEUE_DONE queued={queued}");
                    _view.XBrowserStatusLabel.Text = $"Batch found {pendingPosts.Count:N0} image(s) · {queued:N0} newly queued · downloading before next batch.";
                    await ProcessXBatchDownloadsAsync();
                }

                Dispatcher.UIThread.Post(() =>
                {
                    RefreshXCaptureStats();
                    _view.XBrowserStatusLabel.Text = string.IsNullOrWhiteSpace(_galleryDestination)
                        ? $"Found {added:N0} new image(s). Choose a download folder to start downloads."
                        : _xCollectionRunning
                            ? $"Batch processed · {added:N0} new image(s) · {queued:N0} newly queued · waiting for next batch."
                            : $"Batch finished · {added:N0} new image(s) processed · collection stopped.";
                });

                if (_xCollectionRunning)
                {
                    XCollectionDiagnostics.Log("WEBVIEW_CONTINUE_REQUESTED");
                    await _view.XBrowserWebView.InvokeScript("window.__pictureMobverContinue?.();");
                }
            }
            catch (Exception ex)
            {
                XCollectionDiagnostics.Log("CAPTURE_BATCH_EXCEPTION", ex);
                _xCollectionRunning = false;
                Dispatcher.UIThread.Post(() =>
                {
                    _view.XBrowserStartButton.IsEnabled = true;
                    _view.XBrowserStopButton.IsEnabled = false;
                    _view.XBrowserStatusLabel.Text = $"X capture/download batch failed: {ex.Message}";
                });
            }
        };

        _view.XBrowserOpenButton.Click += (_, _) => NavigateXBrowser();
        _view.XBrowserAddressBox.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                NavigateXBrowser();
            }
        };
        _view.XBrowserCaptureButton.Click += async (_, _) => await CaptureXVisiblePostsAsync();
        _view.XBrowserDestinationButton.Click += async (_, _) =>
        {
            await ChooseGalleryDestinationAsync();
            await QueuePendingXMediaAsync();
        };
        _view.XBrowserStartButton.Click += async (_, _) => await StartXAutomaticCollectionAsync();
        _view.XBrowserStopButton.Click += async (_, _) => await StopXAutomaticCollectionAsync();
        _view.XScrollSpeedSlider.ValueChanged += (_, args) => _view.XScrollSpeedLabel.Text = $"{args.NewValue:0.0} s";
    }

    private async Task QueuePendingXMediaAsync()
    {
        if (string.IsNullOrWhiteSpace(_galleryDestination))
            return;
        try
        {
            await _galleryQueueInitialization;
            var pending = _xProvider.DrainPendingDownloadPosts();
            XCollectionDiagnostics.Log($"DESTINATION_PENDING_DRAINED images={pending.Count} destination={_galleryDestination}");
            var queued = await _galleryQueueViewModel.EnqueueAsync(pending, _galleryDestination);
            XCollectionDiagnostics.Log($"DESTINATION_QUEUE_ENQUEUE_DONE queued={queued}");
            if (pending.Count > 0)
                await ProcessXBatchDownloadsAsync();
            if (_xCollectionRunning)
                await _view.XBrowserWebView.InvokeScript("window.__pictureMobverContinue?.();");
            RefreshXCaptureStats();
            if (queued > 0)
                _view.XBrowserStatusLabel.Text = $"Added {queued:N0} previously discovered image(s) to the queue.";
        }
        catch (Exception ex)
        {
            XCollectionDiagnostics.Log("DESTINATION_ENQUEUE_EXCEPTION", ex);
            _view.XBrowserStatusLabel.Text = $"Could not enqueue previously discovered X media: {ex.Message}";
        }
    }

    private void RefreshXCaptureStats()
    {
        var counts = _galleryQueueViewModel.GetStatusCounts("x");
        var total = counts.Pending + counts.Downloading + counts.Completed + counts.Failed + counts.Unavailable;
        _view.XCaptureStatsLabel.Text =
            $"Posts: {_xProvider.CapturedPostCount:N0} · Posts with images: {_xProvider.PostsWithImagesCount:N0} · Images: {_xProvider.CapturedImageCount:N0} · Queue: {total:N0} · Pending: {counts.Pending:N0} · Downloading: {counts.Downloading:N0} · Downloaded: {counts.Completed:N0} · Failed: {counts.Failed:N0} · Unavailable: {counts.Unavailable:N0}";
    }

    private async Task ProcessXBatchDownloadsAsync()
    {
        _xBatchProcessing = true;
        XCollectionDiagnostics.Log("DOWNLOAD_PROCESS_START");
        try
        {
            var downloadTask = _galleryQueueViewModel.ProcessPendingAsync(_xProvider);
            while (!downloadTask.IsCompleted)
            {
                RefreshXCaptureStats();
                await Task.Delay(250);
            }
            await downloadTask;
            var finalCounts = _galleryQueueViewModel.GetStatusCounts("x");
            XCollectionDiagnostics.Log($"DOWNLOAD_PROCESS_FINISHED pending={finalCounts.Pending} downloading={finalCounts.Downloading} completed={finalCounts.Completed} failed={finalCounts.Failed} unavailable={finalCounts.Unavailable}");
            RefreshXCaptureStats();
        }
        catch (Exception ex)
        {
            XCollectionDiagnostics.Log("DOWNLOAD_PROCESS_EXCEPTION", ex);
            throw;
        }
        finally
        {
            _xBatchProcessing = false;
            if (!_xCollectionRunning)
            {
                _view.XBrowserStartButton.IsEnabled = true;
                _view.XBrowserStopButton.IsEnabled = false;
            }
        }
    }

    private void NavigateXBrowser()
    {
        var value = _view.XBrowserAddressBox.Text?.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("x.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".x.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("twitter.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".twitter.com", StringComparison.OrdinalIgnoreCase)))
        {
            _view.XBrowserStatusLabel.Text = "Only HTTPS pages on x.com or twitter.com are allowed.";
            return;
        }

        _view.XBrowserWebView.Source = uri;
        _view.XBrowserStatusLabel.Text = $"Opening {uri.Host}…";
    }

    private async Task CaptureXVisiblePostsAsync()
    {
        try
        {
            if (_view.XBrowserWebView.Source is null)
            {
                _view.XBrowserStatusLabel.Text = "Open X first.";
                return;
            }
            await _view.XBrowserWebView.InvokeScript(XBrowserCaptureScript);
            _view.XBrowserStatusLabel.Text = "Collecting newly visible posts…";
        }
        catch (Exception ex)
        {
            _view.XBrowserStatusLabel.Text = $"X capture failed: {ex.Message}";
        }
    }

    private async Task StartXAutomaticCollectionAsync()
    {
        try
        {
            if (_view.XBrowserWebView.Source is null)
            {
                _view.XBrowserStatusLabel.Text = "Open X first.";
                return;
            }
            if (_xBatchProcessing)
            {
                _view.XBrowserStatusLabel.Text = "The current download batch is still finishing.";
                return;
            }
            if (string.IsNullOrWhiteSpace(_galleryDestination) || !Directory.Exists(_galleryDestination))
            {
                _view.XBrowserStatusLabel.Text = "Choose a valid download folder before starting collection.";
                await ChooseGalleryDestinationAsync();
                if (string.IsNullOrWhiteSpace(_galleryDestination) || !Directory.Exists(_galleryDestination))
                    return;
            }

            await _view.XBrowserWebView.InvokeScript("window.__pictureMobverStop?.();");
            await _view.XBrowserWebView.InvokeScript(XBrowserBatchCollectorScript);
            var interval = Math.Clamp((int)(_view.XScrollSpeedSlider.Value * 1000), 500, 5000);
            _xCollectionRunning = true;
            await _view.XBrowserWebView.InvokeScript($"window.__pictureMobverStart?.({interval}, 10);");
            _view.XBrowserStartButton.IsEnabled = false;
            _view.XBrowserStopButton.IsEnabled = true;
            _view.XBrowserStatusLabel.Text =
                $"Automatic collection running · batches of 10 posts · downloads finish before the next batch · {interval / 1000d:0.0}s scroll interval.";
        }
        catch (Exception ex)
        {
            _xCollectionRunning = false;
            _view.XBrowserStatusLabel.Text = $"Could not start automatic collection: {ex.Message}";
        }
    }

    private async Task StopXAutomaticCollectionAsync()
    {
        _xCollectionRunning = false;
        try
        {
            await _view.XBrowserWebView.InvokeScript("window.__pictureMobverStop?.();");
        }
        catch (Exception ex)
        {
            _view.XBrowserStatusLabel.Text = $"Could not stop collection: {ex.Message}";
        }
        _view.XBrowserStartButton.IsEnabled = !_xBatchProcessing;
        _view.XBrowserStopButton.IsEnabled = false;
        _view.XBrowserStatusLabel.Text = _xBatchProcessing
            ? "Scrolling stopped. The current download batch will finish before another session can start."
            : "Collection stopped. Captured images remain in the queue.";
    }
}
