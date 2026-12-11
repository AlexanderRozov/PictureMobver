using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Text.Json;
using PictureMobver.Infrastructure.Sources.SiteWebView;

namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private readonly Dictionary<string, SemaphoreSlim> _siteBrowserBatchGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _siteBrowserCollectionsRunning = new(StringComparer.OrdinalIgnoreCase);

    private const string SiteCaptureScript = """
        (async () => {
            const profile = window.__pictureMobverSiteProfile || 'zerochan';
            const root = profile === 'rule34' ? 'rule34.xxx' : 'zerochan.net';
            const seen = window.__pictureMobverSiteSeen || (window.__pictureMobverSiteSeen = new Set());
            const isSiteHost = host => host === root || host.endsWith('.' + root);
            const isMediaUrl = raw => {
                try {
                    const url = new URL(raw, location.href);
                    return url.protocol === 'https:' && isSiteHost(url.hostname) &&
                        /\.(jpe?g|png|webp|gif|avif)$/i.test(url.pathname);
                } catch { return false; }
            };
            const itemIdFrom = raw => {
                try {
                    const url = new URL(raw, location.href);
                    if (profile === 'zerochan')
                        return url.pathname.match(/^\/(\d+)\/?$/)?.[1] || null;
                    const page = url.searchParams.get('page')?.toLowerCase();
                    const section = url.searchParams.get('s')?.toLowerCase();
                    if (page === 'post' && section === 'view')
                        return url.searchParams.get('id') || null;
                    return url.pathname.match(/\/post\/show\/(\d+)/i)?.[1] || null;
                } catch { return null; }
            };
            const isRule34OriginalUrl = raw => {
                try {
                    const url = new URL(raw, location.href);
                    return isMediaUrl(url.href) &&
                        !/(^|\/)(thumbnails?|samples?)(\/|$)/i.test(url.pathname) &&
                        !/(^|[_-])(thumb|sample|preview)([_-]|\.)/i.test(url.pathname);
                } catch { return false; }
            };
            const resolveRule34Original = async (postUrl, itemId) => {
                try {
                    let page = document;
                    if (itemIdFrom(location.href) !== itemId) {
                        const response = await fetch(postUrl, {
                            method: 'GET', credentials: 'include', redirect: 'follow',
                            headers: { 'Accept': 'text/html' }
                        });
                        if (!response.ok) return null;
                        page = new DOMParser().parseFromString(await response.text(), 'text/html');
                    }
                    const mainImage = page.querySelector('img#image, img#main_image');
                    if (!mainImage) return null;
                    for (const candidate of [
                        mainImage.getAttribute('data-file-url'),
                        mainImage.getAttribute('data-original'),
                        mainImage.getAttribute('src'),
                        mainImage.getAttribute('data-src')
                    ]) {
                        if (candidate && isRule34OriginalUrl(candidate))
                            return new URL(candidate, postUrl).href;
                    }
                } catch { }
                return null;
            };
            const anchors = Array.from(document.querySelectorAll('a[href]'));
            const detailImage = profile === 'rule34'
                ? document.querySelector('#image, img#image, img#main_image')
                : document.querySelector('img#large, img#full, img[src*="static.zerochan.net"]');
            if (detailImage)
                anchors.push({ href: location.href, querySelectorAll: () => [detailImage], getAttribute: () => '', querySelector: () => null });

            const captured = [];
            for (const anchor of anchors) {
                const postUrl = anchor.href || location.href;
                const itemId = itemIdFrom(postUrl);
                if (!itemId || !/^\d{1,30}$/.test(itemId) || seen.has(itemId)) continue;
                const images = Array.from(anchor.querySelectorAll('img'));
                let mediaUrls;
                if (profile === 'rule34') {
                    const original = await resolveRule34Original(postUrl, itemId);
                    mediaUrls = original ? [original] : [];
                } else {
                    const urls = [];
                    for (const image of images) {
                        const values = [image.getAttribute('data-original'), image.getAttribute('data-file-url'),
                            image.getAttribute('data-src'), image.currentSrc, image.src, image.getAttribute('srcset') || ''];
                        for (const value of values) {
                            if (!value) continue;
                            for (const part of value.split(',')) {
                                const candidate = part.trim().split(/\s+/)[0];
                                if (candidate && isMediaUrl(candidate)) urls.push(new URL(candidate, location.href).href);
                            }
                        }
                    }
                    mediaUrls = Array.from(new Set(urls));
                }
                if (!mediaUrls.length) continue;
                seen.add(itemId);
                const tags = Array.from(document.querySelectorAll(
                    profile === 'rule34' ? '#tag-list a, .tag-list a, li.tag a' : '.tag-list a, #tags a'))
                    .map(node => (node.textContent || '').trim()).filter(Boolean).slice(0, 64);
                captured.push({
                    itemId, postUrl,
                    title: anchor.querySelector('img[title]')?.getAttribute('title') ||
                        images[0]?.getAttribute('title') || document.querySelector('h1')?.textContent || '',
                    description: images[0]?.alt || '', tags,
                    previewUrl: mediaUrls[0], mediaUrls
                });
            }
            if (captured.length && window.chrome?.webview?.postMessage)
                window.chrome.webview.postMessage(JSON.stringify(captured));
        })();
        """;

    private const string SiteCollectorScript = """
        (() => {
            window.__pictureMobverSiteStop?.();
            const profile = window.__pictureMobverSiteProfile || 'zerochan';
            const root = profile === 'rule34' ? 'rule34.xxx' : 'zerochan.net';
            const seen = window.__pictureMobverSiteSeen || (window.__pictureMobverSiteSeen = new Set());
            const isSiteHost = host => host === root || host.endsWith('.' + root);
            const isMediaUrl = raw => {
                try {
                    const url = new URL(raw, location.href);
                    return url.protocol === 'https:' && isSiteHost(url.hostname) &&
                        /\.(jpe?g|png|webp|gif|avif)$/i.test(url.pathname);
                } catch { return false; }
            };
            const itemIdFrom = raw => {
                try {
                    const url = new URL(raw, location.href);
                    if (profile === 'zerochan')
                        return url.pathname.match(/^\/(\d+)\/?$/)?.[1] || null;
                    const page = url.searchParams.get('page')?.toLowerCase();
                    const section = url.searchParams.get('s')?.toLowerCase();
                    if (page === 'post' && section === 'view')
                        return url.searchParams.get('id') || null;
                    return url.pathname.match(/\/post\/show\/(\d+)/i)?.[1] || null;
                } catch { return null; }
            };
            const isRule34OriginalUrl = raw => {
                try {
                    const url = new URL(raw, location.href);
                    return isMediaUrl(url.href) &&
                        !/(^|\/)(thumbnails?|samples?)(\/|$)/i.test(url.pathname) &&
                        !/(^|[_-])(thumb|sample|preview)([_-]|\.)/i.test(url.pathname);
                } catch { return false; }
            };
            const resolveRule34Original = async (postUrl, itemId) => {
                try {
                    let page = document;
                    if (itemIdFrom(location.href) !== itemId) {
                        const response = await fetch(postUrl, {
                            method: 'GET', credentials: 'include', redirect: 'follow',
                            headers: { 'Accept': 'text/html' }
                        });
                        if (!response.ok) return null;
                        page = new DOMParser().parseFromString(await response.text(), 'text/html');
                    }
                    const mainImage = page.querySelector('img#image, img#main_image');
                    if (!mainImage) return null;
                    for (const candidate of [
                        mainImage.getAttribute('data-file-url'),
                        mainImage.getAttribute('data-original'),
                        mainImage.getAttribute('src'),
                        mainImage.getAttribute('data-src')
                    ]) {
                        if (candidate && isRule34OriginalUrl(candidate))
                            return new URL(candidate, postUrl).href;
                    }
                } catch { }
                return null;
            };
            const scan = async () => {
                const anchors = Array.from(document.querySelectorAll('a[href]'));
                const detailImage = profile === 'rule34'
                    ? document.querySelector('#image, img#image, img#main_image')
                    : document.querySelector('img#large, img#full, img[src*="static.zerochan.net"]');
                if (detailImage)
                    anchors.push({ href: location.href, querySelectorAll: () => [detailImage], getAttribute: () => '', querySelector: () => null });

                const captured = [];
                for (const anchor of anchors) {
                    const postUrl = anchor.href || location.href;
                    const itemId = itemIdFrom(postUrl);
                    if (!itemId || !/^\d{1,30}$/.test(itemId) || seen.has(itemId)) continue;
                    const images = Array.from(anchor.querySelectorAll('img'));
                    let mediaUrls;
                    if (profile === 'rule34') {
                        const original = await resolveRule34Original(postUrl, itemId);
                        mediaUrls = original ? [original] : [];
                    } else {
                        const urls = [];
                        for (const image of images) {
                            const values = [image.getAttribute('data-original'), image.getAttribute('data-file-url'),
                                image.getAttribute('data-src'), image.currentSrc, image.src, image.getAttribute('srcset') || ''];
                            for (const value of values) {
                                if (!value) continue;
                                for (const part of value.split(',')) {
                                    const candidate = part.trim().split(/\s+/)[0];
                                    if (candidate && isMediaUrl(candidate)) urls.push(new URL(candidate, location.href).href);
                                }
                            }
                        }
                        mediaUrls = Array.from(new Set(urls));
                    }
                    if (!mediaUrls.length) continue;
                    seen.add(itemId);
                    const tags = Array.from(document.querySelectorAll(
                        profile === 'rule34' ? '#tag-list a, .tag-list a, li.tag a' : '.tag-list a, #tags a'))
                        .map(node => (node.textContent || '').trim()).filter(Boolean).slice(0, 64);
                    captured.push({
                        itemId, postUrl,
                        title: anchor.querySelector('img[title]')?.getAttribute('title') ||
                            images[0]?.getAttribute('title') || document.querySelector('h1')?.textContent || '',
                        description: images[0]?.alt || '', tags,
                        previewUrl: mediaUrls[0], mediaUrls
                    });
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
            let timer = null;
            const interval = Math.max(500, Math.min(5000,
                Number(window.__pictureMobverSiteInterval) || 1500));
            const step = async () => {
                if (stopped || waitingForHost) return;
                if (await scan() > 0) { waitingForHost = true; return; }
                const atBottom = window.scrollY + window.innerHeight >=
                    document.documentElement.scrollHeight - 8;
                idleAtBottom = atBottom ? idleAtBottom + 1 : 0;
                if (idleAtBottom >= 8) {
                    window.chrome?.webview?.postMessage(JSON.stringify({ type: 'collector-finished' }));
                    window.__pictureMobverSiteStop?.();
                    return;
                }
                window.scrollBy(0, Math.round(window.innerHeight * 0.65));
                timer = setTimeout(step, interval);
            };
            window.__pictureMobverSiteStop = () => {
                stopped = true;
                if (timer) clearTimeout(timer);
                timer = null;
            };
            window.__pictureMobverSiteContinue = () => {
                if (stopped || !waitingForHost) return;
                waitingForHost = false;
                step();
            };
            window.__pictureMobverSiteStart = value => {
                window.__pictureMobverSiteStop?.();
                window.__pictureMobverSiteInterval = value;
                idleAtBottom = 0;
                waitingForHost = false;
                stopped = false;
                step();
            };
            window.__pictureMobverSiteStart(window.__pictureMobverSiteInterval || 1500);
        })();
        """;

    private void ConfigureSiteBrowsers()
    {
        var zerochan = new SiteBrowserControls(
            _view.ZerochanBrowserAddressBox, _view.ZerochanBrowserOpenButton,
            _view.ZerochanBrowserCaptureButton, _view.ZerochanBrowserDestinationButton,
            _view.ZerochanBrowserStatusLabel, _view.ZerochanBrowserStartButton,
            _view.ZerochanBrowserStopButton, _view.ZerochanBrowserDestinationLabel,
            _view.ZerochanCaptureStatsLabel, _view.ZerochanScrollSpeedSlider,
            _view.ZerochanScrollSpeedLabel, _view.ZerochanBrowserWebView);
        var rule34 = new SiteBrowserControls(
            _view.Rule34BrowserAddressBox, _view.Rule34BrowserOpenButton,
            _view.Rule34BrowserCaptureButton, _view.Rule34BrowserDestinationButton,
            _view.Rule34BrowserStatusLabel, _view.Rule34BrowserStartButton,
            _view.Rule34BrowserStopButton, _view.Rule34BrowserDestinationLabel,
            _view.Rule34CaptureStatsLabel, _view.Rule34ScrollSpeedSlider,
            _view.Rule34ScrollSpeedLabel, _view.Rule34BrowserWebView);

        ConfigureSiteBrowser(zerochan, _zerochanWebViewProvider, "zerochan", "Zerochan");
        ConfigureSiteBrowser(rule34, _rule34WebViewProvider, "rule34", "Rule34.xxx");
    }

    private void ConfigureSiteBrowser(
        SiteBrowserControls controls,
        SiteWebViewGalleryProvider provider,
        string profileKey,
        string displayName)
    {
        _siteBrowserBatchGates[provider.SourceId] = new SemaphoreSlim(1, 1);
        controls.AddressBox.Text = profileKey == "zerochan"
            ? "https://www.zerochan.net/"
            : "https://rule34.xxx/index.php?page=post&s=list";

        controls.WebView.EnvironmentRequested += (_, args) =>
        {
            if (args is WindowsWebView2EnvironmentRequestedEventArgs webView2)
            {
                webView2.ProfileName = "PictureMobver" + (profileKey == "zerochan" ? "Zerochan" : "Rule34");
                webView2.UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PictureMobver", profileKey + "WebView2");
                webView2.Language = "en-US";
            }
        };

        controls.WebView.NavigationCompleted += (_, args) =>
        {
            controls.StatusLabel.Text = args.IsSuccess
                ? $"{displayName} page loaded. Browse normally, then capture visible images."
                : $"{displayName} navigation failed. Check the WebView2 Runtime and network connection.";
            if (args.IsSuccess)
                _ = controls.WebView.InvokeScript(
                    $"window.__pictureMobverSiteProfile = {GetSiteProfileJavaScriptLiteral(profileKey)};");
        };

        controls.WebView.WebMessageReceived += async (_, args) =>
        {
            try
            {
                using var payload = JsonDocument.Parse(args.Body);
                if (payload.RootElement.ValueKind == JsonValueKind.Object &&
                    payload.RootElement.TryGetProperty("type", out var type) &&
                    type.GetString() == "collector-finished")
                {
                    _siteBrowserCollectionsRunning.Remove(provider.SourceId);
                    Dispatcher.UIThread.Post(() =>
                    {
                        controls.StartButton.IsEnabled = true;
                        controls.StopButton.IsEnabled = false;
                        controls.StatusLabel.Text = $"{displayName}: reached the end of the loaded page.";
                    });
                    return;
                }

                var added = provider.PublishCapturedItems(args.Body);
                await QueuePendingSiteMediaAsync(provider, controls);
                if (_siteBrowserCollectionsRunning.Contains(provider.SourceId))
                    await controls.WebView.InvokeScript("window.__pictureMobverSiteContinue?.();");
                Dispatcher.UIThread.Post(() =>
                {
                    RefreshSiteBrowserStats(provider, controls);
                    controls.StatusLabel.Text = string.IsNullOrWhiteSpace(_galleryDestination)
                        ? $"Found {added:N0} new image(s). Choose a download folder to queue them."
                        : $"Processed {added:N0} new image(s).";
                });
            }
            catch (Exception ex)
            {
                _siteBrowserCollectionsRunning.Remove(provider.SourceId);
                Dispatcher.UIThread.Post(() =>
                {
                    controls.StartButton.IsEnabled = true;
                    controls.StopButton.IsEnabled = false;
                    controls.StatusLabel.Text = $"{displayName} capture failed: {ex.Message}";
                });
            }
        };

        controls.OpenButton.Click += (_, _) => NavigateSiteBrowser(controls, provider.Profile);
        controls.AddressBox.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter) { args.Handled = true; NavigateSiteBrowser(controls, provider.Profile); }
        };
        controls.CaptureButton.Click += async (_, _) =>
        {
            try
            {
                if (controls.WebView.Source is null)
                {
                    controls.StatusLabel.Text = $"Open {displayName} first.";
                    return;
                }
                await controls.WebView.InvokeScript(
                    $"window.__pictureMobverSiteProfile = {GetSiteProfileJavaScriptLiteral(profileKey)};\n" +
                    SiteCaptureScript);
                controls.StatusLabel.Text = $"Scanning visible {displayName} images…";
            }
            catch (Exception ex) { controls.StatusLabel.Text = $"{displayName} capture failed: {ex.Message}"; }
        };
        controls.DestinationButton.Click += async (_, _) =>
        {
            await ChooseGalleryDestinationAsync();
            UpdateSiteBrowserDestinationLabels();
            await QueuePendingSiteMediaAsync(provider, controls);
        };
        controls.StartButton.Click += async (_, _) =>
        {
            if (controls.WebView.Source is null)
            {
                controls.StatusLabel.Text = $"Open {displayName} first.";
                return;
            }
            if (string.IsNullOrWhiteSpace(_galleryDestination))
            {
                controls.StatusLabel.Text = "Choose a download folder before automatic collection.";
                return;
            }

            _siteBrowserCollectionsRunning.Add(provider.SourceId);
            controls.StartButton.IsEnabled = false;
            controls.StopButton.IsEnabled = true;
            var interval = Math.Max(500, (int)(controls.ScrollSpeedSlider.Value * 1000));
            try
            {
                await controls.WebView.InvokeScript(
                    $"window.__pictureMobverSiteProfile = {GetSiteProfileJavaScriptLiteral(profileKey)};\n" +
                    $"window.__pictureMobverSiteInterval = {interval};\n" + SiteCollectorScript);
                controls.StatusLabel.Text = $"Automatically collecting {displayName} images while scrolling…";
            }
            catch (Exception ex)
            {
                _siteBrowserCollectionsRunning.Remove(provider.SourceId);
                controls.StartButton.IsEnabled = true;
                controls.StopButton.IsEnabled = false;
                controls.StatusLabel.Text = $"Could not start {displayName} collection: {ex.Message}";
            }
        };
        controls.StopButton.Click += async (_, _) =>
        {
            _siteBrowserCollectionsRunning.Remove(provider.SourceId);
            await controls.WebView.InvokeScript("window.__pictureMobverSiteStop?.();");
            controls.StartButton.IsEnabled = true;
            controls.StopButton.IsEnabled = false;
            controls.StatusLabel.Text = $"{displayName} collection stopped.";
        };
        controls.ScrollSpeedSlider.ValueChanged += (_, args) =>
            controls.ScrollSpeedLabel.Text = $"{args.NewValue:0.0} s";
        controls.DestinationLabel.Text = _galleryDestination ?? "No download folder selected";
        RefreshSiteBrowserStats(provider, controls);
    }

    private static string GetSiteProfileJavaScriptLiteral(string profileKey) =>
        profileKey switch
        {
            "zerochan" => "'zerochan'",
            "rule34" => "'rule34'",
            _ => throw new ArgumentOutOfRangeException(nameof(profileKey), profileKey, "Unknown site profile.")
        };

    private static void NavigateSiteBrowser(SiteBrowserControls controls, SiteWebViewProfile profile)
    {
        var value = controls.AddressBox.Text?.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !profile.IsSiteHost(uri.Host))
        {
            controls.StatusLabel.Text = $"Only HTTPS pages on {profile.SiteHost} are allowed.";
            return;
        }
        controls.WebView.Source = uri;
        controls.StatusLabel.Text = $"Opening {uri.Host}…";
    }

    private async Task QueuePendingSiteMediaAsync(
        SiteWebViewGalleryProvider provider,
        SiteBrowserControls controls)
    {
        if (string.IsNullOrWhiteSpace(_galleryDestination))
        {
            RefreshSiteBrowserStats(provider, controls);
            return;
        }

        var gate = _siteBrowserBatchGates[provider.SourceId];
        await gate.WaitAsync();
        try
        {
            await _galleryQueueInitialization;
            var pending = provider.DrainPendingDownloadPosts();
            if (pending.Count > 0)
            {
                var queued = await _galleryQueueViewModel.EnqueueAsync(pending, _galleryDestination);
                if (queued > 0)
                    await _galleryQueueViewModel.ProcessPendingAsync(provider);
            }
            RefreshSiteBrowserStats(provider, controls);
        }
        catch (Exception ex)
        {
            controls.StatusLabel.Text = $"Could not enqueue {provider.DisplayName} media: {ex.Message}";
        }
        finally
        {
            gate.Release();
        }
    }

    private void RefreshSiteBrowserStats(
        SiteWebViewGalleryProvider provider,
        SiteBrowserControls controls)
    {
        var counts = _galleryQueueViewModel.GetStatusCounts(provider.SourceId);
        var total = counts.Pending + counts.Downloading + counts.Completed + counts.Failed + counts.Unavailable;
        controls.StatsLabel.Text =
            $"Posts: {provider.CapturedItemCount:N0} · Images: {provider.CapturedImageCount:N0} · " +
            $"Queue: {total:N0} · Pending: {counts.Pending:N0} · Downloaded: {counts.Completed:N0} · Failed: {counts.Failed:N0}";
    }

    private void UpdateSiteBrowserDestinationLabels()
    {
        var label = _galleryDestination ?? "No download folder selected";
        _view.ZerochanBrowserDestinationLabel.Text = label;
        _view.Rule34BrowserDestinationLabel.Text = label;
    }

    private sealed record SiteBrowserControls(
        TextBox AddressBox,
        Button OpenButton,
        Button CaptureButton,
        Button DestinationButton,
        TextBlock StatusLabel,
        Button StartButton,
        Button StopButton,
        TextBlock DestinationLabel,
        TextBlock StatsLabel,
        Slider ScrollSpeedSlider,
        TextBlock ScrollSpeedLabel,
        NativeWebView WebView);
}
