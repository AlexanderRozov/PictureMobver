using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PictureMobver.App.Features.Duplicates;
using PictureMobver.App.Features.Retouch.Views;
using PictureMobver.Application.Catalog;
using PictureMobver.Application.Sources;
using PictureMobver.Core;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Core.Duplicates;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.Infrastructure.Duplicates;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Text.Json;

namespace PictureMobver.App;

public sealed partial class MainWindow : Window
{
    private const int ScanBatchSize = 128;
    private const int MaxGalleryPreviewItems = 100;
    private const int GalleryThumbnailConcurrency = 8;
    private const int GalleryThumbnailBatchSize = 32;
    private const int LargeGalleryThumbnailThreshold = 10_000;
    private const int GallerySearchPageConcurrency = 4;
    private const int GallerySearchSafetyPageLimit = 2_500;
    private const int GalleryPreviewMaxAttempts = 3;
    private readonly LocalFolderImageSourceProvider _sourceProvider = new();
    private readonly StreamImageCatalog _catalog;
    private readonly IImagePreviewProvider _previewProvider;
    private readonly FileSortService _sorter = new();
    private readonly SqliteDuplicateIndexRepository _duplicateRepository = new();
    private readonly ObservableCollection<ImageFile> _images = [];
    private readonly List<SortDestination> _destinations = [];
    private readonly List<Button> _destinationButtons = [];
    private SortDestination? _activeDestination;
    private readonly Stack<SortOperation> _undo = new();
    private WriteableBitmap? _bitmap;
    private Bitmap? _galleryPreviewBitmap;
    private readonly Task _galleryQueueInitialization;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _previewCancellation;
    private string? _source;
    private string? _activeSourceId;
    private int _index;
    private bool _sortInProgress;
    private readonly DanbooruGalleryProvider _danbooruProvider = new();
    private readonly GelbooruGalleryProvider _gelbooruProvider = new();
    private readonly E621GalleryProvider _e621Provider = new();
    private readonly XWebViewGalleryProvider _xProvider = new();
    private readonly YandereGalleryProvider _yandereProvider = new();
    private readonly Rule34GalleryProvider _rule34Provider = new();
    private readonly EHentaiGalleryProvider _ehentaiProvider = new();
    private bool _updatingUiScale;
    private readonly HashSet<string> _selectedGallerySourceIds = new(StringComparer.OrdinalIgnoreCase) { "danbooru" };
    private readonly GallerySourceProviderRegistry _galleryProviders;
    private readonly GalleryDownloadQueue _galleryQueue = new();
    private readonly ObservableCollection<GalleryPostPreview> _galleryPosts = [];
    private CancellationTokenSource? _galleryPreviewCancellation;
    private CancellationTokenSource? _galleryThumbnailsCancellation;
    private CancellationTokenSource? _galleryDownloadCancellation;
    private string? _galleryDestination;
    private bool _xCollectionRunning;
    private bool _xBatchProcessing;
    private LocalGalleryFileIndex _localGalleryFileIndex = new();
    private string? _localGalleryIndexedDirectory;
    private string? _localGalleryIndexBuildingDirectory;
    private Task _localGalleryIndexRefreshTask = Task.CompletedTask;
    private int _galleryPage = 1;
    private bool _galleryHasMore;
    private bool _gallerySearchInProgress;
    private bool _galleryDownloadRunning;
    private bool _isApplyingQueueOrder;
    private readonly List<string> _gallerySelectedTags = [];
    private readonly List<string> _galleryExcludedTags = [];
    // Byte-bounded LRU: only disposable thumbnail/preview bytes live here; user originals never do.
    private readonly WeightedLruCache<string, byte[]> _galleryThumbnailCache =
        new(64L * 1024 * 1024);
    private readonly GalleryThumbnailBitmapLru _galleryThumbnailBitmapCache =
        new(128L * 1024 * 1024);
    private IReadOnlyList<GalleryPostPreview> _galleryThumbnailItems = [];
    private ScrollViewer? _galleryResultsScrollViewer;
    private int _galleryThumbnailNextIndex;
    private int _galleryThumbnailGeneration;
    private bool _galleryThumbnailBatchLoading;
    private bool _galleryThumbnailRestoreLoading;
    private bool _galleryThumbnailsSuppressedForLargeResult;
    private bool _isSyncingGallerySelection;
    private readonly HashSet<GalleryPostPreview> _galleryThumbnailViewportPrioritySeen = [];
    private CancellationTokenSource? _galleryTagSuggestionCancellation;
    private CancellationTokenSource? _galleryNegativeTagSuggestionCancellation;

    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        ConfigureXBrowser();
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            Hide();
        };
        _catalog = new StreamImageCatalog(new ImageSourceProviderRegistry([_sourceProvider]));
        _galleryProviders = new GallerySourceProviderRegistry([
            _danbooruProvider, _gelbooruProvider, _e621Provider, _yandereProvider, _rule34Provider, _ehentaiProvider, _xProvider
        ]);
        var sourceOptions = _galleryProviders.Providers
            .Select(provider => new GallerySourceOption(provider.SourceId, provider.DisplayName))
            .OrderBy(option => option.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var option in sourceOptions)
        {
            var sourceCheckBox = new CheckBox
            {
                Content = option.Name,
                Tag = option.Id,
                IsChecked = _selectedGallerySourceIds.Contains(option.Id),
                Margin = new Thickness(5, 1),
                FontSize = 11
            };
            sourceCheckBox.IsCheckedChanged += async (_, _) =>
            {
                if (sourceCheckBox.IsChecked == true) _selectedGallerySourceIds.Add(option.Id);
                else _selectedGallerySourceIds.Remove(option.Id);
                _galleryPage = 1;
                GalleryFooterLabel.Text = _selectedGallerySourceIds.Count == 0
                    ? "Select at least one gallery source"
                    : $"Selected sources: {string.Join(", ", GetSelectedGalleryProviders().Select(x => x.DisplayName))}";
                if (_galleryPosts.Count > 0 && _selectedGallerySourceIds.Count > 0)
                    await SearchGalleryAsync(true);
            };
            GallerySourceSelectors.Children.Add(sourceCheckBox);
        }
        _previewProvider = new CachedImagePreviewProvider(new SkiaImagePreviewProvider(_sourceProvider, maxConcurrentDecodes: 2));
        ImageList.ItemsSource = _images;
        GalleryResultsList.ItemsSource = _galleryPosts;
        GalleryResultsList.AttachedToVisualTree += (_, _) =>
            Dispatcher.UIThread.Post(AttachGalleryResultsScrollViewer);
        GalleryResultsList.SelectionChanged += async (_, _) =>
        {
            SyncGallerySelectionFromList();
            await ShowGalleryPostAsync();
        };
        GalleryResultsList.DoubleTapped += async (_, _) => await OpenGalleryImageViewerAsync();
        GallerySearchButton.Click += async (_, _) => await SearchGalleryAsync(true);
        GalleryAddTagButton.Click += (_, _) => AddGalleryTag(GalleryTagInput.Text);
        GalleryTagInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; AddGalleryTag(GalleryTagInput.Text); }
        };
        GalleryTagInput.TextChanged += async (_, _) => await RefreshGalleryTagSuggestionsAsync();
        // Selection can change when async suggestions are refreshed. Do not mutate
        // the input from SelectionChanged: only an explicit user action adds a tag.
        GalleryTagSuggestions.PointerReleased += (_, e) =>
        {
            if (e.GetCurrentPoint(GalleryTagSuggestions).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased &&
                GalleryTagSuggestions.SelectedItem is string tag)
                AddGalleryTag(tag);
        };
        GalleryTagSuggestions.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && GalleryTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                AddGalleryTag(tag);
                GalleryTagInput.Focus();
            }
        };
        GalleryAddNegativeTagButton.Click += (_, _) => AddGalleryTag(GalleryNegativeTagInput.Text, negative: true);
        GalleryNegativeTagInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; AddGalleryTag(GalleryNegativeTagInput.Text, negative: true); }
        };
        GalleryNegativeTagInput.TextChanged += async (_, _) => await RefreshGalleryTagSuggestionsAsync(negative: true);
        GalleryNegativeTagSuggestions.PointerReleased += (_, e) =>
        {
            if (e.GetCurrentPoint(GalleryNegativeTagSuggestions).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased &&
                GalleryNegativeTagSuggestions.SelectedItem is string tag)
                AddGalleryTag(tag, negative: true);
        };
        GalleryNegativeTagSuggestions.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && GalleryNegativeTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                AddGalleryTag(tag, negative: true);
                GalleryNegativeTagInput.Focus();
            }
        };
        GallerySearchBox.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await SearchGalleryAsync(true); } };
        GalleryDestinationButton.Click += async (_, _) => { await ChooseGalleryDestinationAsync(); await QueuePendingXMediaAsync(); };
        SettingsButton2.Click += async (_, _) => await ShowGallerySettingsAsync();
        GalleryDownloadCurrentButton.Click += async (_, _) => await EnqueueSelectedGalleryPostAsync();
        GalleryDownloadAllButton.Click += async (_, _) => await EnqueueGalleryResultsAsync();
        GalleryDownloadAllPagesButton.Click += async (_, _) => await ToggleDownloadAllAsync();
        GalleryDownloadAllStopButton.Click += (_, _) => StopDownloadAll();
        GalleryQueuePauseButton.Click += (_, _) => PauseGalleryDownloads();
        GalleryQueueResumeButton.Click += async (_, _) => await ResumeGalleryDownloadsAsync();
        GalleryQueueOrderComboBox.SelectionChanged += async (_, _) => await ChangeGalleryQueueOrderAsync();
        GalleryQueueRetryButton.Click += async (_, _) => await RetryFailedGalleryDownloadsAsync();
        GalleryQueueRemoveSelectedButton.Click += async (_, _) => await RemoveSelectedGalleryQueueItemsAsync();
        GalleryQueueClearCompletedButton.Click += async (_, _) => await ClearCompletedGalleryQueueItemsAsync();
        GalleryQueueClearAllButton.Click += async (_, _) => await ClearAllGalleryQueueItemsAsync();
        UiScaleLocalSlider.ValueChanged += (_, e) => ApplyUiScale(e.NewValue);
        UiScaleGallerySlider.ValueChanged += (_, e) => ApplyUiScale(e.NewValue);
        UiScaleDownloadsSlider.ValueChanged += (_, e) => ApplyUiScale(e.NewValue);
        _galleryQueueInitialization = LoadGalleryQueueAsync();
        OpenSourceButton.Click += async (_, _) => await ChooseSource();
        RescanButton.Click += async (_, _) => await Scan();
        AddDestinationButton.Click += async (_, _) => await AddDestination();
        PreviousButton.Click += (_, _) => Navigate(-1);
        SkipButton.Click += (_, _) => Navigate(1);
        UndoButton.Click += async (_, _) => await Undo();
        RetouchButton.Click += (_, _) => OpenRetouchWindow();
        RetouchSelectedButton.Click += (_, _) => OpenRetouchWindow();
        DuplicateFinderButton.Click += (_, _) => OpenDuplicateFinderWindow();
        KeyDown += HandleWindowKeyDown;
        ImageList.SelectionChanged += async (_, _) =>
        {
            if (ImageList.SelectedIndex >= 0 && ImageList.SelectedIndex != _index)
            {
                _index = ImageList.SelectedIndex;
                await ShowImage();
            }
        };
        UpdateControls();
        LoadDownloadAllSettings();
        XBrowserDestinationLabel.Text = string.IsNullOrWhiteSpace(_galleryDestination) ? "No download folder selected" : _galleryDestination;
        _ = EnsureLocalGalleryFileIndexAsync();
    }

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
                    .flatMap(value => value.split(',').map(part => part.trim().split(/\\s+/)[0]))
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
                        .flatMap(value => value.split(',').map(part => part.trim().split(/\\s+/)[0]))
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
        XBrowserWebView.EnvironmentRequested += (_, args) =>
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

        XBrowserWebView.NavigationCompleted += (_, args) =>
        {
            XBrowserStatusLabel.Text = args.IsSuccess
                ? "X page loaded. Sign in if needed, scroll the feed, then capture visible posts."
                : "X page navigation failed. Check the WebView2 Runtime and network connection.";
        };

        XBrowserWebView.WebMessageReceived += async (_, args) =>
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
                        XBrowserStartButton.IsEnabled = true;
                        XBrowserStopButton.IsEnabled = false;
                        XBrowserStatusLabel.Text = "Reached the end of the currently available X timeline.";
                    });
                    return;
                }

                var added = _xProvider.PublishCapturedPosts(args.Body, XIncludeQuotedCheckBox.IsChecked == true);
                XCollectionDiagnostics.Log($"POSTS_PUBLISHED newImages={added} posts={_xProvider.CapturedPostCount} images={_xProvider.CapturedImageCount} includeQuoted={XIncludeQuotedCheckBox.IsChecked == true}");
                await _galleryQueueInitialization;
                var pendingPosts = _xProvider.DrainPendingDownloadPosts();
                XCollectionDiagnostics.Log($"PENDING_DRAINED images={pendingPosts.Count} destinationSelected={!string.IsNullOrWhiteSpace(_galleryDestination)}");
                var queued = 0;
                if (pendingPosts.Count > 0 && !string.IsNullOrWhiteSpace(_galleryDestination))
                {
                    XCollectionDiagnostics.Log($"QUEUE_ENQUEUE_START images={pendingPosts.Count} destination={_galleryDestination}");
                    queued = await _galleryQueue.EnqueueAsync(pendingPosts, _galleryDestination);
                    XCollectionDiagnostics.Log($"QUEUE_ENQUEUE_DONE queued={queued}");
                    XBrowserStatusLabel.Text = $"Batch found {pendingPosts.Count:N0} image(s) · {queued:N0} newly queued · downloading before next batch.";
                    await ProcessXBatchDownloadsAsync();
                }

                Dispatcher.UIThread.Post(() =>
                {
                    RefreshXCaptureStats();
                    XBrowserStatusLabel.Text = string.IsNullOrWhiteSpace(_galleryDestination)
                        ? $"Found {added:N0} new image(s). Choose a download folder to start downloads."
                        : _xCollectionRunning
                            ? $"Batch processed · {added:N0} new image(s) · {queued:N0} newly queued · waiting for next batch."
                            : $"Batch finished · {added:N0} new image(s) processed · collection stopped.";
                });

                if (_xCollectionRunning)
                {
                    XCollectionDiagnostics.Log("WEBVIEW_CONTINUE_REQUESTED");
                    await XBrowserWebView.InvokeScript("window.__pictureMobverContinue?.();");
                }
            }
            catch (Exception ex)
            {
                XCollectionDiagnostics.Log("CAPTURE_BATCH_EXCEPTION", ex);
                _xCollectionRunning = false;
                Dispatcher.UIThread.Post(() =>
                {
                    XBrowserStartButton.IsEnabled = true;
                    XBrowserStopButton.IsEnabled = false;
                    XBrowserStatusLabel.Text = $"X capture/download batch failed: {ex.Message}";
                });
            }
        };

        XBrowserOpenButton.Click += (_, _) => NavigateXBrowser();
        XBrowserAddressBox.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                NavigateXBrowser();
            }
        };
        XBrowserCaptureButton.Click += async (_, _) => await CaptureXVisiblePostsAsync();
        XBrowserDestinationButton.Click += async (_, _) => { await ChooseGalleryDestinationAsync(); await QueuePendingXMediaAsync(); };
        XBrowserStartButton.Click += async (_, _) => await StartXAutomaticCollectionAsync();
        XBrowserStopButton.Click += async (_, _) => await StopXAutomaticCollectionAsync();
        XScrollSpeedSlider.ValueChanged += (_, args) => XScrollSpeedLabel.Text = $"{args.NewValue:0.0} s";
    }

    private async Task QueuePendingXMediaAsync()
    {
        if (string.IsNullOrWhiteSpace(_galleryDestination)) return;
        try
        {
            await _galleryQueueInitialization;
            var pending = _xProvider.DrainPendingDownloadPosts();
            XCollectionDiagnostics.Log($"DESTINATION_PENDING_DRAINED images={pending.Count} destination={_galleryDestination}");
            var queued = await _galleryQueue.EnqueueAsync(pending, _galleryDestination);
            XCollectionDiagnostics.Log($"DESTINATION_QUEUE_ENQUEUE_DONE queued={queued}");
            if (pending.Count > 0)
                await ProcessXBatchDownloadsAsync();
            if (_xCollectionRunning)
                await XBrowserWebView.InvokeScript("window.__pictureMobverContinue?.();");
            RefreshXCaptureStats();
            if (queued > 0) XBrowserStatusLabel.Text = $"Added {queued:N0} previously discovered image(s) to the queue.";
        }
        catch (Exception ex)
        {
            XCollectionDiagnostics.Log("DESTINATION_ENQUEUE_EXCEPTION", ex);
            XBrowserStatusLabel.Text = $"Could not enqueue previously discovered X media: {ex.Message}";
        }
    }

    private void RefreshXCaptureStats()
    {
        var counts = _galleryQueue.GetStatusCounts("x");
        var total = counts.Pending + counts.Downloading + counts.Completed + counts.Failed + counts.Unavailable;
        XCaptureStatsLabel.Text = $"Posts: {_xProvider.CapturedPostCount:N0} · Posts with images: {_xProvider.PostsWithImagesCount:N0} · Images: {_xProvider.CapturedImageCount:N0} · Queue: {total:N0} · Pending: {counts.Pending:N0} · Downloading: {counts.Downloading:N0} · Downloaded: {counts.Completed:N0} · Failed: {counts.Failed:N0} · Unavailable: {counts.Unavailable:N0}";
    }

    private async Task ProcessXBatchDownloadsAsync()
    {
        _xBatchProcessing = true;
        XCollectionDiagnostics.Log("DOWNLOAD_PROCESS_START");
        try
        {
            var downloadTask = _galleryQueue.ProcessPendingAsync(_xProvider);
            while (!downloadTask.IsCompleted)
            {
                RefreshXCaptureStats();
                await Task.Delay(250);
            }
            await downloadTask;
            var finalCounts = _galleryQueue.GetStatusCounts("x");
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
                XBrowserStartButton.IsEnabled = true;
                XBrowserStopButton.IsEnabled = false;
            }
        }
    }

    private void NavigateXBrowser()
    {
        var value = XBrowserAddressBox.Text?.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("x.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".x.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("twitter.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".twitter.com", StringComparison.OrdinalIgnoreCase)))
        {
            XBrowserStatusLabel.Text = "Only HTTPS pages on x.com or twitter.com are allowed.";
            return;
        }

        XBrowserWebView.Source = uri;
        XBrowserStatusLabel.Text = $"Opening {uri.Host}…";
    }

    private async Task CaptureXVisiblePostsAsync()
    {
        try
        {
            if (XBrowserWebView.Source is null) { XBrowserStatusLabel.Text = "Open X first."; return; }
            await XBrowserWebView.InvokeScript(XBrowserCaptureScript);
            XBrowserStatusLabel.Text = "Collecting newly visible posts…";
        }
        catch (Exception ex) { XBrowserStatusLabel.Text = $"X capture failed: {ex.Message}"; }
    }

    private async Task StartXAutomaticCollectionAsync()
    {
        try
        {
            if (XBrowserWebView.Source is null) { XBrowserStatusLabel.Text = "Open X first."; return; }
            if (_xBatchProcessing) { XBrowserStatusLabel.Text = "The current download batch is still finishing."; return; }
            if (string.IsNullOrWhiteSpace(_galleryDestination) || !Directory.Exists(_galleryDestination))
            {
                XBrowserStatusLabel.Text = "Choose a valid download folder before starting collection.";
                await ChooseGalleryDestinationAsync();
                if (string.IsNullOrWhiteSpace(_galleryDestination) || !Directory.Exists(_galleryDestination))
                    return;
            }

            await XBrowserWebView.InvokeScript("window.__pictureMobverStop?.();");
            await XBrowserWebView.InvokeScript(XBrowserBatchCollectorScript);
            var interval = Math.Clamp((int)(XScrollSpeedSlider.Value * 1000), 500, 5000);
            _xCollectionRunning = true;
            await XBrowserWebView.InvokeScript($"window.__pictureMobverStart?.({interval}, 10);");
            XBrowserStartButton.IsEnabled = false;
            XBrowserStopButton.IsEnabled = true;
            XBrowserStatusLabel.Text = $"Automatic collection running · batches of 10 posts · downloads finish before the next batch · {interval / 1000d:0.0}s scroll interval.";
        }
        catch (Exception ex)
        {
            _xCollectionRunning = false;
            XBrowserStatusLabel.Text = $"Could not start automatic collection: {ex.Message}";
        }
    }

    private async Task StopXAutomaticCollectionAsync()
    {
        _xCollectionRunning = false;
        try { await XBrowserWebView.InvokeScript("window.__pictureMobverStop?.();"); }
        catch (Exception ex) { XBrowserStatusLabel.Text = $"Could not stop collection: {ex.Message}"; }
        XBrowserStartButton.IsEnabled = !_xBatchProcessing;
        XBrowserStopButton.IsEnabled = false;
        XBrowserStatusLabel.Text = _xBatchProcessing
            ? "Scrolling stopped. The current download batch will finish before another session can start."
            : "Collection stopped. Captured images remain in the queue.";
    }

    private void OpenDuplicateFinderWindow()
    {
        var window = new DuplicateFinderWindow();
        window.Closed += async (_, _) => await RefreshDuplicateHighlightsAsync();
        window.Show(this);
    }

    private async void ReviewDuplicateGroup_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || control.DataContext is not ImageFile image)
            return;
        try
        {
            var result = await _duplicateRepository.LoadLastCompletedScanAsync();
            var fullPath = Path.GetFullPath(image.FullPath);
            var group = result?.ExactGroups.Concat(result.VisualGroups).FirstOrDefault(candidate =>
                candidate.Files.Any(file => Path.GetFullPath(file.FullPath).Equals(fullPath, StringComparison.OrdinalIgnoreCase)));
            if (group is null)
            {
                StatusLabel.Text = "Duplicate group is no longer present in the last completed scan. Run Find duplicates again.";
                await RefreshDuplicateHighlightsAsync();
                return;
            }
            await new DuplicateReviewWindow(group, _duplicateRepository).ShowDialog(this);
            await RefreshDuplicateHighlightsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusLabel.Text = $"Could not open duplicate review: {ex.Message}";
        }
    }

    private async Task RefreshDuplicateHighlightsAsync()
    {
        try
        {
            var result = await _duplicateRepository.LoadLastCompletedScanAsync();
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (result is not null)
            {
                foreach (var file in result.Files)
                    labels[Path.GetFullPath(file.FullPath)] = "UNIQUE · scanned, no duplicate match";
                for (var index = 0; index < result.ExactGroups.Count; index++)
                {
                    var group = result.ExactGroups[index];
                    var label = $"EXACT DUPLICATE · group {index + 1} · {group.Files.Count} files · recoverable {FormatByteCount(group.WastedBytes)}";
                    foreach (var file in group.Files) labels[Path.GetFullPath(file.FullPath)] = label;
                }
                for (var index = 0; index < result.VisualGroups.Count; index++)
                {
                    var group = result.VisualGroups[index];
                    var label = $"VISUAL MATCH · group {index + 1} · {group.Files.Count} files · recoverable {FormatByteCount(group.WastedBytes)}";
                    foreach (var file in group.Files)
                        labels.TryAdd(Path.GetFullPath(file.FullPath), label);
                }
            }

            for (var index = 0; index < _images.Count; index++)
            {
                var image = _images[index];
                labels.TryGetValue(Path.GetFullPath(image.FullPath), out var label);
                if (!string.Equals(image.DuplicateLabel, label, StringComparison.Ordinal))
                    _images[index] = image with { DuplicateLabel = label };
            }
            if (labels.Count > 0)
                StatusLabel.Text = $"Duplicate highlights loaded · {labels.Count:N0} files · based on the last completed scan";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusLabel.Text = $"Could not load duplicate highlights: {ex.Message}";
        }
    }

    private sealed record GallerySourceOption(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private async Task LoadGalleryQueueAsync()
    {
        try
        {
            await _galleryQueue.LoadAsync();
            _isApplyingQueueOrder = true;
            GalleryQueueOrderComboBox.SelectedIndex = _galleryQueue.QueueOrder switch
            {
                GalleryDownloadOrder.NewestFirst => 1,
                GalleryDownloadOrder.PostIdAscending => 2,
                GalleryDownloadOrder.PostIdDescending => 3,
                _ => 0
            };
            _isApplyingQueueOrder = false;
            RefreshGalleryQueueView();
        }
        catch (Exception ex)
        {
            _isApplyingQueueOrder = false;
            GalleryStatusLabel.Text = $"Queue restore failed: {ex.Message}";
        }
    }

    private string BuildGalleryQuery()
    {
        var parts = new List<string>(_gallerySelectedTags);
        parts.AddRange(_galleryExcludedTags.Select(tag => $"-{tag}"));
        var advanced = GallerySearchBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(advanced))
            parts.AddRange(advanced.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return string.Join(' ', parts.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private async Task SearchGalleryAsync(bool resetPage, int? fallbackPage = null)
    {
        if (_gallerySearchInProgress) return;
        if (_downloadAllRunning && !_downloadAllStartingDiscovery && !_downloadAllNavigating)
        {
            GalleryStatusLabel.Text = "Stop Download all before changing the search or page";
            return;
        }
        var selectedProviders = GetSelectedGalleryProviders();
        if (selectedProviders.Count == 0)
        {
            GalleryStatusLabel.Text = "Select at least one gallery source";
            return;
        }
        if (!_downloadAllRunning)
            _downloadAllSearchCancellationRequested = false;
        if (resetPage) _galleryPage = 1;
        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailsCancellation?.Dispose();
        _galleryThumbnailsCancellation = new CancellationTokenSource();
        _galleryThumbnailGeneration++;
        _galleryThumbnailBatchLoading = false;
        _galleryThumbnailRestoreLoading = false;
        _galleryThumbnailsSuppressedForLargeResult = false;
        _galleryThumbnailItems = [];
        _galleryThumbnailNextIndex = 0;
        _galleryThumbnailViewportPrioritySeen.Clear();
        _gallerySearchInProgress = true;
        var livePostKeys = new HashSet<(string SourceId, long Id)>();
        _galleryThumbnailBitmapCache.Clear();
        foreach (var oldItem in _galleryPosts)
        {
            oldItem.PropertyChanged -= OnGalleryPostPreviewPropertyChanged;
            oldItem.Dispose();
        }
        _galleryPosts.Clear();
        _galleryThumbnailItems = [];
        SetGallerySearchUiState(isLoading: true);
        GalleryStatusLabel.Text = $"Loading all results from {selectedProviders.Count} source(s)…";
        try
        {
            await EnsureLocalGalleryFileIndexAsync();
            var query = BuildGalleryQuery();
            var pages = new List<GallerySearchPage>(selectedProviders.Count);
            var incompleteSources = new List<string>();
            var batchSize = (int)GalleryPageSizeSlider.Value;

            foreach (var provider in selectedProviders)
            {
                if (_downloadAllNavigating)
                {
                    // The background Download all workflow intentionally advances one page at a time.
                    GalleryStatusLabel.Text = $"Searching {provider.DisplayName} · page {_galleryPage}…";
                    pages.Add(await SearchGalleryPageWithRetriesAsync(
                        provider, new GallerySearchRequest(query, _galleryPage, batchSize)));
                    continue;
                }

                // Gelbooru limits a single search window on some deployments even when
                // the site contains more matching posts. Walk the result set in stable ID
                // ranges so searches larger than the server window are not silently truncated.
                const int gelbooruSearchWindowLimit = 8_400; // 42 HTML posts × 200 pages
                const int maxGelbooruCursorWindows = 100;
                var allProviderPosts = new List<GalleryPost>();
                var seenPostIds = new HashSet<long>();
                var cursorWindows = 0;
                GallerySearchPage? summaryMetadataPage = null;
                long estimatedCountAcrossWindows = 0;
                var allWindowsHaveEstimatedCount = true;
                var canUseGelbooruCursor = provider.SourceId.Equals("gelbooru", StringComparison.OrdinalIgnoreCase) &&
                    !query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Any(term => term.StartsWith("id:", StringComparison.OrdinalIgnoreCase));
                var activeQuery = canUseGelbooruCursor
                    ? $"{string.Join(' ', query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Where(term => !term.StartsWith("sort:", StringComparison.OrdinalIgnoreCase) &&
                                       !term.StartsWith("order:", StringComparison.OrdinalIgnoreCase)))} sort:id:desc"
                    : query;

                while (true)
                {
                    var chunkPosts = new List<GalleryPost>();
                    GallerySearchPage? lastPage = null;
                    GallerySearchPage? windowFirstPage = null;
                    var stopLoading = false;
                    var reachedSafetyLimit = false;
                    string? earlyTerminationReason = null;

                    var providerPageLimit = _downloadAllRunning && _downloadAllPageLimit > 0
                        ? Math.Min(GallerySearchSafetyPageLimit, _downloadAllPageLimit)
                        : GallerySearchSafetyPageLimit;
                    for (var firstPageNumber = 1;
                         firstPageNumber <= providerPageLimit && !stopLoading;
                         firstPageNumber += GallerySearchPageConcurrency)
                    {
                        if (_downloadAllSearchCancellationRequested)
                            throw new OperationCanceledException();
                        if (_downloadAllRunning)
                            _downloadAllCancellation?.Token.ThrowIfCancellationRequested();

                        var pageNumbers = Enumerable.Range(firstPageNumber, GallerySearchPageConcurrency)
                            .Where(pageNumber => pageNumber <= providerPageLimit)
                            .ToArray();
                        GalleryStatusLabel.Text =
                            $"Loading gallery · {provider.DisplayName} · pages {pageNumbers[0]}–{pageNumbers[^1]} · {allProviderPosts.Count:N0} posts collected…";

                        var pageTasks = pageNumbers.Select(pageNumber =>
                            SearchGalleryPageWithRetriesAsync(
                                provider, new GallerySearchRequest(activeQuery, pageNumber, batchSize)));
                        var pageBatch = await Task.WhenAll(pageTasks);
                        if (_downloadAllSearchCancellationRequested)
                            throw new OperationCanceledException();
                        if (_downloadAllRunning)
                            _downloadAllCancellation?.Token.ThrowIfCancellationRequested();

                        for (var pageIndex = 0; pageIndex < pageBatch.Length; pageIndex++)
                        {
                            var page = pageBatch[pageIndex];
                            summaryMetadataPage ??= page;
                            windowFirstPage ??= page;
                            lastPage = page;

                            if (!_galleryThumbnailsSuppressedForLargeResult && windowFirstPage.Page == page.Page && page.Page == 1)
                            {
                                var estimatedTotal = estimatedCountAcrossWindows;
                                if (page.TotalCount is long totalCount)
                                    estimatedTotal += totalCount;
                                else if (page.TotalPages is int totalPages)
                                    estimatedTotal += (long)totalPages * batchSize;

                                if (estimatedTotal > LargeGalleryThumbnailThreshold ||
                                    _galleryPosts.Count + page.Posts.Count > LargeGalleryThumbnailThreshold)
                                    SuppressGalleryThumbnailsForLargeResult(
                                        Math.Max(estimatedTotal, _galleryPosts.Count + page.Posts.Count));
                            }

                            foreach (var post in page.Posts)
                            {
                                if (seenPostIds.Add(post.Id))
                                {
                                    chunkPosts.Add(post);
                                    allProviderPosts.Add(post);

                                    if (!GalleryPostTagFilter.IsExcludedByTags(post, _galleryExcludedTags) &&
                                        livePostKeys.Add((post.SourceId, post.Id)))
                                    {
                                        var preview = new GalleryPostPreview(post, page.Page);
                                        ApplyLocalGalleryFile(preview);
                                        preview.PropertyChanged += OnGalleryPostPreviewPropertyChanged;
                                        _galleryPosts.Add(preview);
                                        if (!_downloadAllRunning)
                                            GalleryDownloadAllPagesButton.IsEnabled = true;

                                        if (_downloadAllDiscoveryChannel is not null)
                                            await QueueDiscoveredDownloadAsync(preview, page.Page);
                                    }
                                }
                            }

                            var providerStillHasPages = page.TotalPages.HasValue && page.Page < page.TotalPages.Value;
                            if (page.Posts.Count == 0)
                            {
                                if (providerStillHasPages)
                                    earlyTerminationReason =
                                        $"page {page.Page} was empty although the source reports {page.TotalPages:N0} pages";
                                stopLoading = true;
                                break;
                            }

                            if (!page.HasMore && !providerStillHasPages)
                            {
                                stopLoading = true;
                                break;
                            }

                            if (page.TotalPages.HasValue && page.Page >= page.TotalPages.Value)
                            {
                                stopLoading = true;
                                break;
                            }
                        }

                        _galleryThumbnailItems = _galleryPosts.ToArray();
                        if (!_galleryThumbnailBatchLoading &&
                            _galleryThumbnailNextIndex < _galleryThumbnailItems.Count)
                            _ = LoadNextGalleryThumbnailBatchAsync();

                        if (_downloadAllRunning && _downloadAllPageLimit > 0 &&
                            firstPageNumber + pageNumbers.Length > _downloadAllPageLimit)
                        {
                            stopLoading = true;
                        }
                        else if (_downloadAllRunning && _downloadAllImageLimit > 0 &&
                                 _downloadAllPipelineState is { } pipelineState &&
                                 Volatile.Read(ref pipelineState.Total) >= _downloadAllImageLimit)
                        {
                            stopLoading = true;
                        }
                        else if (!stopLoading && firstPageNumber + pageNumbers.Length > GallerySearchSafetyPageLimit)
                        {
                            reachedSafetyLimit = true;
                        }
                    }

                    if (!stopLoading && lastPage is not null &&
                        (lastPage.HasMore ||
                         (lastPage.TotalPages.HasValue && lastPage.Page < lastPage.TotalPages.Value)))
                        reachedSafetyLimit = true;

                    if (windowFirstPage?.TotalCount is long windowEstimate)
                        estimatedCountAcrossWindows += windowEstimate;
                    else
                        allWindowsHaveEstimatedCount = false;

                    if (reachedSafetyLimit)
                    {
                        incompleteSources.Add(
                            $"{provider.DisplayName}: safety limit reached ({GallerySearchSafetyPageLimit:N0} pages in one ID range)");
                        break;
                    }

                    // If a server truncates search results at a fixed number of pages,
                    // continue after the largest post ID. This is also safe when the
                    // original result set is smaller: the follow-up query simply returns no posts.
                    var minPostId = chunkPosts.Count > 0 ? chunkPosts.Min(post => post.Id) : 0;
                    var reachedGelbooruWindowBoundary =
                        chunkPosts.Count >= gelbooruSearchWindowLimit ||
                        (lastPage?.Page >= 200 && chunkPosts.Count > 0);
                    var imageLimitReached = _downloadAllRunning &&
                        _downloadAllImageLimit > 0 &&
                        _downloadAllPipelineState is { } stateAtLimit &&
                        Volatile.Read(ref stateAtLimit.Total) >= _downloadAllImageLimit;
                    var shouldContinueById = canUseGelbooruCursor &&
                        !(_downloadAllRunning && _downloadAllPageLimit > 0) &&
                        !imageLimitReached &&
                        reachedGelbooruWindowBoundary &&
                        minPostId > 0 &&
                        cursorWindows < maxGelbooruCursorWindows;

                    if (shouldContinueById)
                    {
                        var stableTerms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .Where(term => !term.StartsWith("sort:", StringComparison.OrdinalIgnoreCase) &&
                                           !term.StartsWith("order:", StringComparison.OrdinalIgnoreCase));
                        activeQuery = $"{string.Join(' ', stableTerms)} id:<{minPostId} sort:id:desc";
                        cursorWindows++;
                        continue;
                    }

                    if (cursorWindows > 0 && chunkPosts.Count == 0 &&
                        !(summaryMetadataPage is { IsTotalCountExact: true, TotalCount: long exactTotal } &&
                          exactTotal <= allProviderPosts.Count))
                    {
                        incompleteSources.Add(
                            $"{provider.DisplayName}: the ID continuation returned no new posts; results beyond the server search window could not be verified");
                    }

                    if (earlyTerminationReason is not null)
                        incompleteSources.Add($"{provider.DisplayName}: {earlyTerminationReason}");

                    if (canUseGelbooruCursor && reachedGelbooruWindowBoundary &&
                        cursorWindows >= maxGelbooruCursorWindows)
                        incompleteSources.Add(
                            $"{provider.DisplayName}: reached {maxGelbooruCursorWindows} ID-range windows");

                    break;
                }

                var hasExactTotal = summaryMetadataPage?.IsTotalCountExact == true;
                var aggregateTotal = hasExactTotal
                    ? summaryMetadataPage?.TotalCount
                    : allWindowsHaveEstimatedCount ? estimatedCountAcrossWindows : null;
                var summaryPage = new GallerySearchPage(
                    allProviderPosts.ToArray(),
                    1,
                    false,
                    aggregateTotal,
                    hasExactTotal,
                    null);
                pages.Add(summaryPage);
            }


            _galleryHasMore = pages.Any(page => page.HasMore);
            GallerySourceStatsPanel.Children.Clear();
            foreach (var (page, index) in pages.Select((value, index) => (value, index)))
            {
                var provider = selectedProviders[index];
                var imageCount = page.TotalCount.HasValue
                    ? $"{(page.IsTotalCountExact ? string.Empty : "≈")}{page.TotalCount.Value:N0} images"
                    : "image total unknown";
                var pageCount = !_downloadAllNavigating
                    ? $"{page.Posts.Count:N0} posts loaded"
                    : page.TotalPages.HasValue
                        ? $"page {_galleryPage:N0} of {(page.IsTotalCountExact ? string.Empty : "≈")}{page.TotalPages.Value:N0}"
                        : page.HasMore
                            ? $"page {_galleryPage:N0} · more pages available, total unknown"
                            : $"page {_galleryPage:N0} · last page reached, total unknown";
                var row = new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#202329")),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 5),
                    Child = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = provider.DisplayName, FontWeight = FontWeight.SemiBold, FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#E8EAF0")) },
                            new TextBlock { Text = $"{imageCount} · {pageCount}", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#AAB0BC")), TextWrapping = TextWrapping.Wrap }
                        }
                    }
                };
                GallerySourceStatsPanel.Children.Add(row);
            }
            var knownTotals = pages.Where(page => page.TotalCount.HasValue).ToArray();
            var allCountsExact = knownTotals.Length == pages.Count && knownTotals.All(page => page.IsTotalCountExact);
            var combinedTotal = allCountsExact ? knownTotals.Sum(page => page.TotalCount!.Value) : (long?)null;
            var countSummary = combinedTotal.HasValue
                ? $"{combinedTotal.Value:N0} exact images across selected sources"
                : knownTotals.Length > 0
                    ? "Some source totals are estimates or unavailable"
                    : "Source totals unavailable";
            var completeGalleryLoaded = !_downloadAllNavigating && incompleteSources.Count == 0;
            GalleryPageLabel.Text = completeGalleryLoaded
                ? "All pages loaded"
                : incompleteSources.Count > 0
                    ? "Partial results · safety limit reached"
                    : $"Page {_galleryPage}";
            GalleryMetadataLabel.Text = $"{_galleryPosts.Count:N0} posts shown · {countSummary}\nQuery: {(string.IsNullOrWhiteSpace(query) ? "(all)" : query)}";
            GalleryStatusLabel.Text = completeGalleryLoaded
                ? $"Loaded {_galleryPosts.Count:N0} results from {selectedProviders.Count} source(s)"
                : $"Page {_galleryPage} · {_galleryPosts.Count} results from {selectedProviders.Count} source(s)";
            GalleryResultsList.SelectedIndex = _galleryPosts.Count > 0 ? 0 : -1;
            // Keep the search-scoped token alive: the new gallery prefetch pipeline
            // must use the token created at search start, not an already-cancelled one.
            _galleryThumbnailItems = _galleryPosts.ToArray();
            _galleryThumbnailNextIndex = _galleryThumbnailsSuppressedForLargeResult
                ? _galleryThumbnailItems.Count
                : 0;
            _galleryThumbnailSettledCount = _galleryThumbnailItems.Count(
                item => item.ThumbnailLoaded || item.ThumbnailFailed);
            var finalSearchStatus = incompleteSources.Count == 0
                ? $"Loaded {_galleryPosts.Count:N0} results from {selectedProviders.Count} source(s)"
                : $"Loaded {_galleryPosts.Count:N0} results, but some sources may be incomplete: {string.Join("; ", incompleteSources)}";
            GalleryStatusLabel.Text = _galleryThumbnailsSuppressedForLargeResult
                ? $"{finalSearchStatus} · thumbnails disabled for large gallery"
                : finalSearchStatus;
            if (!_galleryThumbnailsSuppressedForLargeResult && _galleryPosts.Count > 0)
                _ = LoadNextGalleryThumbnailBatchAsync();
        }
        catch (OperationCanceledException)
        {
            // Download all was paused or stopped; the pipeline will be resumed from the saved search.
        }
        catch (Exception ex)
        {
            if (_downloadAllDiscoveryChannel is not null)
                _downloadAllDiscoveryFailed = true;
            GalleryStatusLabel.Text = $"Search failed: {ex.Message}";
            if (!resetPage && fallbackPage.HasValue) _galleryPage = fallbackPage.Value;
            GalleryPageLabel.Text = $"Page {_galleryPage}";
        }
        finally
        {
            _gallerySearchInProgress = false;
            if (!_downloadAllSeedingExistingPosts)
                _downloadAllDiscoveryChannel?.Writer.TryComplete();
            SetGallerySearchUiState(isLoading: false);
        }
    }

    private void SetGallerySearchUiState(bool isLoading)
    {
        GallerySearchProgressBar.IsVisible = isLoading;
        GallerySearchProgressBar.IsIndeterminate = isLoading;
        GallerySearchButton.IsEnabled = !isLoading && !_downloadAllRunning;
        GalleryDownloadCurrentButton.IsEnabled = !isLoading && !_downloadAllRunning;
        GalleryDownloadAllButton.IsEnabled = !isLoading && !_downloadAllRunning;
        // Keep the button active during Download all's internal page transition so it can be paused.
        GalleryDownloadAllPagesButton.IsEnabled = !isLoading || _downloadAllRunning || _galleryPosts.Count > 0;
        UpdateGalleryQueueControlState();
    }

    private void UpdateGalleryQueueControlState()
    {
        var hasPendingItems = _galleryQueue.Items.Any(item =>
            item.Status is global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Pending
                or global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Downloading);

        GalleryQueuePauseButton.IsEnabled = _galleryDownloadRunning;
        GalleryQueueResumeButton.IsEnabled =
            hasPendingItems && !_galleryDownloadRunning && !_gallerySearchInProgress && !_downloadAllRunning;
    }

    private void AddGalleryTag(string? rawTag, bool negative = false)
    {
        var tag = rawTag?.Trim();
        if (string.IsNullOrWhiteSpace(tag)) return;
        tag = tag.Replace(' ', '_');

        var target = negative ? _galleryExcludedTags : _gallerySelectedTags;
        var opposite = negative ? _gallerySelectedTags : _galleryExcludedTags;
        opposite.RemoveAll(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase));
        if (!target.Contains(tag, StringComparer.OrdinalIgnoreCase)) target.Add(tag);

        if (negative)
        {
            GalleryNegativeTagInput.Text = string.Empty;
            GalleryNegativeTagSuggestions.IsVisible = false;
        }
        else
        {
            GalleryTagInput.Text = string.Empty;
            GalleryTagSuggestions.IsVisible = false;
        }
        RenderGallerySelectedTags();
        if (GalleryResultsList.SelectedItem is GalleryPostPreview selected)
            RenderGalleryPostTags(selected.Post);
    }

    private void RemoveGalleryTag(string tag, bool negative = false)
    {
        var target = negative ? _galleryExcludedTags : _gallerySelectedTags;
        target.RemoveAll(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase));
        RenderGallerySelectedTags();
    }

    private void RenderGallerySelectedTags()
    {
        GallerySelectedTags.Children.Clear();
        foreach (var tag in _gallerySelectedTags.ToArray())
        {
            var chip = new Button { Content = $"+ {tag}  ×", Padding = new Thickness(7, 3), Margin = new Thickness(2), MinHeight = 28, FontSize = 10 };
            chip.Click += (_, _) => RemoveGalleryTag(tag);
            GallerySelectedTags.Children.Add(chip);
        }

        GalleryNegativeSelectedTags.Children.Clear();
        foreach (var tag in _galleryExcludedTags.ToArray())
        {
            var chip = new Button
            {
                Content = $"− {tag}  ×",
                Padding = new Thickness(7, 3),
                Margin = new Thickness(2),
                MinHeight = 28,
                FontSize = 10,
                Background = new SolidColorBrush(Color.Parse("#4A292D")),
                Foreground = new SolidColorBrush(Color.Parse("#F0B8B8"))
            };
            chip.Click += (_, _) => RemoveGalleryTag(tag, negative: true);
            GalleryNegativeSelectedTags.Children.Add(chip);
        }
    }

    private async Task RefreshGalleryTagSuggestionsAsync(bool negative = false)
    {
        var input = negative ? GalleryNegativeTagInput : GalleryTagInput;
        var suggestionsList = negative ? GalleryNegativeTagSuggestions : GalleryTagSuggestions;
        var previousCancellation = negative ? _galleryNegativeTagSuggestionCancellation : _galleryTagSuggestionCancellation;
        previousCancellation?.Cancel();

        var prefix = input.Text?.Trim() ?? string.Empty;
        if (prefix.Length < 2)
        {
            suggestionsList.IsVisible = false;
            suggestionsList.ItemsSource = null;
            return;
        }

        var cancellation = new CancellationTokenSource();
        if (negative) _galleryNegativeTagSuggestionCancellation = cancellation;
        else _galleryTagSuggestionCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            await Task.Delay(300, token);
            var provider = GetSelectedGalleryProviders().FirstOrDefault();
            if (provider is null) return;

            var suggestions = await provider.SuggestTagsAsync(prefix, token);
            if (token.IsCancellationRequested ||
                !string.Equals(input.Text?.Trim(), prefix, StringComparison.Ordinal))
                return;

            suggestionsList.ItemsSource = suggestions;
            suggestionsList.IsVisible = suggestions.Count > 0;
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!token.IsCancellationRequested)
                suggestionsList.IsVisible = false;
        }
        finally
        {
            if (negative && ReferenceEquals(_galleryNegativeTagSuggestionCancellation, cancellation))
                _galleryNegativeTagSuggestionCancellation = null;
            else if (!negative && ReferenceEquals(_galleryTagSuggestionCancellation, cancellation))
                _galleryTagSuggestionCancellation = null;
            cancellation.Dispose();
        }
    }

    private void AttachGalleryResultsScrollViewer()
    {
        if (_galleryResultsScrollViewer is not null) return;
        _galleryResultsScrollViewer = GalleryResultsList.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        if (_galleryResultsScrollViewer is not null)
            _galleryResultsScrollViewer.ScrollChanged += OnGalleryResultsScrollChanged;
    }

    private async void OnGalleryResultsScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_galleryResultsScrollViewer is null || _galleryResultsScrollViewer.Viewport.Height <= 0)
            return;

        // The gallery-wide scheduler already owns every pending item. Scrolling only
        // requests restoration of evicted visible bitmaps; it must not start a second
        // producer or compete with the background batch pipeline.
        await RestoreVisibleGalleryThumbnailWindowAsync();
    }

    private GalleryPostPreview[] GetVisibleGalleryThumbnailWindow()
    {
        if (_galleryResultsScrollViewer is null ||
            _galleryResultsScrollViewer.Viewport.Height <= 0 ||
            _galleryThumbnailItems.Count == 0)
            return [];

        // Keep the estimate aligned with the VirtualizingWrapPanel's configured item size.
        const double itemWidth = 182d;
        const double itemHeight = 226d;
        var columns = Math.Max(1, (int)(_galleryResultsScrollViewer.Viewport.Width / itemWidth));
        var firstVisibleRow = Math.Max(0, (int)(_galleryResultsScrollViewer.Offset.Y / itemHeight));
        var visibleRows = Math.Max(1, (int)Math.Ceiling(_galleryResultsScrollViewer.Viewport.Height / itemHeight));
        var firstIndex = Math.Max(0, (firstVisibleRow - 2) * columns);
        var itemCount = Math.Min(_galleryThumbnailItems.Count - firstIndex, (visibleRows + 4) * columns);
        return itemCount <= 0
            ? []
            : _galleryThumbnailItems.Skip(firstIndex).Take(itemCount).ToArray();
    }

    private void SuppressGalleryThumbnailsForLargeResult(long estimatedTotal)
    {
        if (_galleryThumbnailsSuppressedForLargeResult)
            return;

        _galleryThumbnailsSuppressedForLargeResult = true;
        _galleryThumbnailNextIndex = _galleryThumbnailItems.Count;
        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailBitmapCache.Clear();
        GalleryStatusLabel.Text =
            $"Large result set (~{estimatedTotal:N0}+) · thumbnail downloads disabled to reduce disk/network I/O";
        GallerySearchProgressBar.IsVisible = false;
    }

    private async Task RestoreVisibleGalleryThumbnailWindowAsync()
    {
        if (_galleryThumbnailsSuppressedForLargeResult ||
            _galleryThumbnailRestoreLoading || _galleryThumbnailBatchLoading ||
            _galleryResultsScrollViewer is null || _galleryThumbnailItems.Count == 0)
            return;

        // Keep the visible window warm after LRU eviction. Fetching is still performed
        // through the same bounded loader; the background scheduler owns initial acquisition.
        var window = GetVisibleGalleryThumbnailWindow();
        if (window.Length == 0) return;
        foreach (var item in window)
            _galleryThumbnailBitmapCache.Touch(item);

        var missing = window
            .Where(item => item.Thumbnail is null && !item.ThumbnailFailed)
            .ToArray();
        if (missing.Length == 0) return;

        _galleryThumbnailRestoreLoading = true;
        try
        {
            await LoadGalleryThumbnailsAsync(missing, _galleryThumbnailsCancellation?.Token ?? CancellationToken.None);
        }
        finally
        {
            _galleryThumbnailRestoreLoading = false;
        }
    }

    private async Task LoadNextGalleryThumbnailBatchAsync()
    {
        if (_galleryThumbnailsSuppressedForLargeResult ||
            _galleryThumbnailBatchLoading || _galleryThumbnailRestoreLoading ||
            _galleryThumbnailNextIndex >= _galleryThumbnailItems.Count)
            return;

        var generation = _galleryThumbnailGeneration;
        var items = _galleryThumbnailItems;
        var token = _galleryThumbnailsCancellation?.Token ?? CancellationToken.None;
        _galleryThumbnailBatchLoading = true;
        try
        {
            // Thumbnail acquisition is a gallery-wide background pipeline. It must not
            // depend on the ScrollViewer position or on whether an item is realized by
            // VirtualizingWrapPanel.
            while (_galleryThumbnailNextIndex < items.Count)
            {
                token.ThrowIfCancellationRequested();
                if (generation != _galleryThumbnailGeneration) return;

                // Promote newly visible, not-yet-fetched items ahead of the sequential
                // background cursor. The same bounded worker pool handles both priorities.
                var visiblePriority = GetVisibleGalleryThumbnailWindow()
                    .Where(item => item.Thumbnail is null &&
                                   !item.ThumbnailFailed &&
                                   _galleryThumbnailViewportPrioritySeen.Add(item))
                    .Take(Math.Min(24, GalleryThumbnailBatchSize))
                    .ToArray();
                var prioritized = visiblePriority.ToHashSet();
                var background = items
                    .Skip(_galleryThumbnailNextIndex)
                    .Where(item => !prioritized.Contains(item) &&
                                   !item.ThumbnailLoaded && !item.ThumbnailFailed)
                    .Take(GalleryThumbnailBatchSize - visiblePriority.Length);
                var batch = visiblePriority.Concat(background).Distinct().ToArray();

                if (batch.Length == 0)
                {
                    while (_galleryThumbnailNextIndex < items.Count &&
                           (items[_galleryThumbnailNextIndex].ThumbnailLoaded ||
                            items[_galleryThumbnailNextIndex].ThumbnailFailed))
                        _galleryThumbnailNextIndex++;
                    if (_galleryThumbnailNextIndex >= items.Count)
                        break;

                    // A non-settled item remains at the cursor; do not silently skip it.
                    batch = [items[_galleryThumbnailNextIndex]];
                }

                await LoadGalleryThumbnailsAsync(batch, token);

                if (generation != _galleryThumbnailGeneration) return;
                var batchSettled = batch.All(item => item.ThumbnailLoaded || item.ThumbnailFailed);
                if (!batchSettled)
                    break;

                while (_galleryThumbnailNextIndex < items.Count &&
                       (items[_galleryThumbnailNextIndex].ThumbnailLoaded ||
                        items[_galleryThumbnailNextIndex].ThumbnailFailed))
                    _galleryThumbnailNextIndex++;
            }
        }
        catch (OperationCanceledException)
        {
            // A new search replaced this gallery's thumbnail pipeline.
        }
        finally
        {
            if (generation == _galleryThumbnailGeneration)
                _galleryThumbnailBatchLoading = false;
        }

        // The pipeline may have evicted bitmaps that are currently in the viewport.
        // Rehydrate that small visible window once background acquisition has settled.
        if (generation == _galleryThumbnailGeneration && !token.IsCancellationRequested)
        {
            await RestoreVisibleGalleryThumbnailWindowAsync();
            if (!_galleryThumbnailBatchLoading &&
                _galleryThumbnailNextIndex < _galleryThumbnailItems.Count)
                _ = LoadNextGalleryThumbnailBatchAsync();
            if (_galleryThumbnailNextIndex >= items.Count &&
                string.Equals(GalleryStatusLabel.Text?.Split('·')[0].Trim(),
                    "Loading gallery thumbnails", StringComparison.Ordinal))
            {
                if (!_downloadAllRunning)
                    GalleryStatusLabel.Text = $"Gallery thumbnails processed · {items.Count:N0}/{items.Count:N0}";
            }
        }
    }

    private async Task LoadGalleryThumbnailsAsync(
        IReadOnlyList<GalleryPostPreview> posts,
        CancellationToken token)
    {
        if (_galleryThumbnailsSuppressedForLargeResult)
            return;

        // All batches and viewport restoration share the gallery-scoped token.
        // Starting a visible-window restore must not cancel the background pipeline.
        // Count settled items across the entire gallery, not just this batch or
        // the viewport restoration window. This keeps progress monotonic and meaningful.
        _galleryThumbnailSettledCount = _galleryThumbnailItems.Count(
            item => item.ThumbnailLoaded || item.ThumbnailFailed);

        var channel = Channel.CreateBounded<GalleryPostPreview>(
            new BoundedChannelOptions(GalleryThumbnailConcurrency * 2)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleWriter = true,
                SingleReader = false
            });

        async Task ProduceAsync()
        {
            try
            {
                foreach (var item in posts)
                {
                    token.ThrowIfCancellationRequested();
                    if (item.Thumbnail is null)
                        await channel.Writer.WriteAsync(item, token);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                channel.Writer.TryComplete();
            }
        }

        async Task ConsumeAsync()
        {
            try
            {
                await foreach (var item in channel.Reader.ReadAllAsync(token))
                {
                    for (var attempt = 1; attempt <= GalleryPreviewMaxAttempts; attempt++)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var bitmap = await TryLoadThumbnailAsync(item, token);
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                if (token.IsCancellationRequested) bitmap.Dispose();
                                else
                                {
                                    var wasSettled = item.ThumbnailLoaded || item.ThumbnailFailed;
                                    item.Thumbnail = bitmap;
                                    item.ThumbnailLoaded = true;
                                    _galleryThumbnailBitmapCache.Touch(item);
                                    if (!wasSettled)
                                        ReportGalleryThumbnailProgress(_galleryThumbnailItems.Count);
                                }
                            });
                            break;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception) when (attempt < GalleryPreviewMaxAttempts)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), token);
                        }
                        catch (Exception)
                        {
                            // Keep the result usable even if its thumbnail is unavailable.
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                var wasSettled = item.ThumbnailLoaded || item.ThumbnailFailed;
                                item.ThumbnailFailed = true;
                                if (!wasSettled)
                                    ReportGalleryThumbnailProgress(_galleryThumbnailItems.Count);
                            });
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        var producer = ProduceAsync();
        var consumers = Enumerable.Range(0, GalleryThumbnailConcurrency)
            .Select(_ => ConsumeAsync())
            .ToArray();

        try
        {
            await Task.WhenAll(consumers.Append(producer));
        }
        catch (OperationCanceledException) { }
    }

    private int _galleryThumbnailSettledCount;

    private void ReportGalleryThumbnailProgress(int total)
    {
        var settled = Interlocked.Increment(ref _galleryThumbnailSettledCount);
        GallerySearchProgressBar.IsVisible = true;
        GallerySearchProgressBar.IsIndeterminate = false;
        GallerySearchProgressBar.Value = total == 0 ? 100 : Math.Clamp(settled * 100d / total, 0d, 100d);
        if (!_downloadAllRunning)
            GalleryStatusLabel.Text = $"Loading gallery thumbnails · {settled:N0}/{total:N0} settled";
    }

    private async Task<Bitmap> TryLoadThumbnailAsync(GalleryPostPreview item, CancellationToken token)
    {
        if (item.LocalFilePath is { } localPath)
        {
            if (!File.Exists(localPath))
            {
                InvalidateLocalGalleryFile(item);
            }
            else
            {
                try
                {
                    return await Task.Run(() =>
                    {
                        using var localStream = File.OpenRead(localPath);
                        return Bitmap.DecodeToWidth(localStream, 320);
                    }, token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception)
                {
                    // Keep a valid indexed file even if this decoder cannot preview its format.
                    if (!File.Exists(localPath))
                        InvalidateLocalGalleryFile(item);
                }
            }
        }

        byte[]? imageBytes = null;
        Exception? lastThumbnailError = null;
        var sourceId = item.Post.SourceId;
        // Never fall back to FileUrl for a thumbnail: it can be the full-size original.
        // The full-size URL is reserved for the image viewer and the download pipeline.
        var thumbnailCandidates = new[] { item.Post.PreviewUrl }
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var candidateUrl in thumbnailCandidates)
        {
            if (_galleryThumbnailCache.TryGet(candidateUrl, out imageBytes))
                break;

            try
            {
                if (!Uri.TryCreate(candidateUrl, UriKind.Absolute, out var thumbnailUri) ||
                    thumbnailUri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("Invalid thumbnail URL.");

                await using var requestPermit = await _galleryQueue.AcquireProviderRequestAsync(sourceId, token);
                await using var stream = await _galleryProviders.GetRequired(sourceId)
                    .OpenReadAsync(thumbnailUri, token);
                var candidateBytes = await ReadGalleryImageBytesAsync(stream, 4 * 1024 * 1024, token);
                if (LooksLikeHtmlResponse(candidateBytes))
                    throw new InvalidDataException("The source returned HTML instead of a thumbnail.");

                imageBytes = candidateBytes;
                _galleryQueue.ReportProviderRequestSuccess(sourceId);

                // Bounded in-memory cache: used for back/forward navigation and by the large preview.
                if (imageBytes.Length <= 512 * 1024)
                    _galleryThumbnailCache.Set(candidateUrl, imageBytes, imageBytes.Length);
                break;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastThumbnailError = ex;
                if (ex is HttpRequestException httpError && IsTransientGalleryHttpFailure(httpError))
                    _galleryQueue.ReportProviderRequestFailure(sourceId,
                        httpError.StatusCode == System.Net.HttpStatusCode.TooManyRequests);
                else if (ex is InvalidDataException or IOException)
                    _galleryQueue.ReportProviderRequestFailure(sourceId);
            }
        }

        if (imageBytes is null)
            throw lastThumbnailError ?? new InvalidDataException("No usable thumbnail URL.");

        using var bitmapStream = new MemoryStream(imageBytes, writable: false);
        return new Bitmap(bitmapStream);
    }

    private async Task OpenGalleryImageViewerAsync()
    {
        if (GalleryResultsList.SelectedItem is not GalleryPostPreview selected || _galleryPosts.Count == 0)
            return;
        _galleryThumbnailBitmapCache.Touch(selected);

        var posts = _galleryPosts.Select(item => item.Post).ToArray();
        var index = Array.FindIndex(posts, post =>
            post.SourceId.Equals(selected.Post.SourceId, StringComparison.OrdinalIgnoreCase) &&
            post.Id == selected.Post.Id);
        if (index < 0) return;

        var localFiles = new Dictionary<(string SourceId, long Id), LocalGalleryFile>();
        foreach (var preview in _galleryPosts)
        {
            if (_localGalleryFileIndex.TryGet(preview.Post.SourceId, preview.Post.Id, out var localFile))
                localFiles.TryAdd((preview.Post.SourceId, preview.Post.Id), localFile);
        }
        var viewer = new GalleryImageViewerWindow(_galleryProviders, posts, index, localFiles);
        await viewer.ShowDialog(this);
    }

    private void SyncGallerySelectionFromList()
    {
        if (_isSyncingGallerySelection) return;
        _isSyncingGallerySelection = true;
        try
        {
            var selected = GalleryResultsList.SelectedItems?
                .OfType<GalleryPostPreview>()
                .ToHashSet() ?? [];
            foreach (var item in _galleryPosts)
                item.IsSelected = selected.Contains(item);
        }
        finally
        {
            _isSyncingGallerySelection = false;
        }
    }

    private void OnGalleryPostPreviewPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_isSyncingGallerySelection || e.PropertyName != nameof(GalleryPostPreview.IsSelected) ||
            sender is not GalleryPostPreview item || GalleryResultsList.SelectedItems is not { } selectedItems)
            return;

        _isSyncingGallerySelection = true;
        try
        {
            if (item.IsSelected)
            {
                if (!selectedItems.Contains(item))
                    selectedItems.Add(item);
            }
            else if (selectedItems.Contains(item))
            {
                selectedItems.Remove(item);
            }
        }
        finally
        {
            _isSyncingGallerySelection = false;
        }
    }

    private async Task ShowGalleryPostAsync()
    {
        if (GalleryResultsList.SelectedItem is not GalleryPostPreview selected) return;
        _galleryThumbnailBitmapCache.Touch(selected);
        var post = selected.Post;
        GallerySelectedPostLabel.Text = $"{post.SourceId} · Post #{post.Id}" + (post.Rating is null ? string.Empty : $" · Rating {post.Rating}");
        GalleryPreviewDetailsLabel.Text = $"{post.DimensionsText} · {post.FileExtension.ToUpperInvariant()} · {post.FileSizeText}";
        RenderGalleryPostTags(post);
        GalleryPreviewErrorLabel.Text = "Loading preview…";
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryPreviewCancellation = new CancellationTokenSource();
        var token = _galleryPreviewCancellation.Token;
        GalleryPreviewImage.Source = null;
        _galleryPreviewBitmap?.Dispose();
        _galleryPreviewBitmap = null;

        if (selected.LocalFilePath is { } localPreviewPath)
        {
            if (!File.Exists(localPreviewPath))
            {
                InvalidateLocalGalleryFile(selected);
            }
            else
            {
                try
                {
                    var localBitmap = await Task.Run(() =>
                    {
                        using var localStream = File.OpenRead(localPreviewPath);
                        return Bitmap.DecodeToWidth(localStream, 1400);
                    }, token);
                    if (token.IsCancellationRequested) { localBitmap.Dispose(); return; }
                    _galleryPreviewBitmap = localBitmap;
                    GalleryPreviewImage.Source = localBitmap;
                    GalleryPreviewErrorLabel.Text = string.Empty;
                    var localInfo = new FileInfo(localPreviewPath);
                    GalleryPreviewDetailsLabel.Text =
                        $"{post.Width?.ToString() ?? localBitmap.PixelSize.Width.ToString("N0")} × {post.Height?.ToString() ?? localBitmap.PixelSize.Height.ToString("N0")} · " +
                        $"{post.FileExtension.ToUpperInvariant()} · {FormatByteCount(localInfo.Length)} local {(selected.LocalFileIsSample ? "sample" : "original")}";
                    return;
                }
                catch (OperationCanceledException) { return; }
                catch
                {
                    // Fall through to the remote preview if the local file disappeared or cannot be decoded.
                    if (!File.Exists(localPreviewPath))
                        InvalidateLocalGalleryFile(selected);
                }
            }
        }

        var candidates = new[] { post.PreviewUrl, post.FileUrl }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase);
        Exception? lastError = null;
        foreach (var url in candidates)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var mediaUri) ||
                    mediaUri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("The provider returned an invalid or non-HTTPS media URL.");

                byte[] bytes;
                if (_galleryThumbnailCache.TryGet(url, out var cachedBytes))
                {
                    bytes = cachedBytes;
                }
                else
                {
                    await using var requestPermit = await _galleryQueue.AcquireProviderRequestAsync(post.SourceId, token);
                    await using var input = await _galleryProviders.GetRequired(post.SourceId)
                        .OpenReadAsync(mediaUri, token);
                    bytes = await ReadGalleryImageBytesAsync(input, 32 * 1024 * 1024, token);
                    if (LooksLikeHtmlResponse(bytes))
                        throw new InvalidDataException("The server returned HTML instead of an image (possible hotlink protection or access challenge).");
                    if (bytes.Length <= 512 * 1024)
                        _galleryThumbnailCache.Set(url, bytes, bytes.Length);
                }

                using var memory = new MemoryStream(bytes, writable: false);
                var bitmap = new Bitmap(memory);
                if (token.IsCancellationRequested) { bitmap.Dispose(); return; }
                _galleryQueue.ReportProviderRequestSuccess(post.SourceId);
                _galleryPreviewBitmap = bitmap;
                GalleryPreviewImage.Source = bitmap;
                GalleryPreviewErrorLabel.Text = string.Empty;
                GalleryPreviewDetailsLabel.Text = $"{post.Width?.ToString() ?? "?"} × {post.Height?.ToString() ?? "?"} · {post.FileExtension.ToUpperInvariant()} · {FormatByteCount(bytes.LongLength)} actual response · {post.FileSizeText} reported by source";
                return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (ex is HttpRequestException httpError && IsTransientGalleryHttpFailure(httpError))
                    _galleryQueue.ReportProviderRequestFailure(post.SourceId,
                        httpError.StatusCode == System.Net.HttpStatusCode.TooManyRequests);
                else if (ex is IOException || ex is InvalidDataException)
                    _galleryQueue.ReportProviderRequestFailure(post.SourceId);
                lastError = new InvalidDataException($"{post.SourceId} #{post.Id}: {ex.Message}", ex);
            }
        }

        if (!token.IsCancellationRequested)
        {
            var reason = lastError?.Message ?? "No usable image URL";
            GalleryPreviewErrorLabel.Text = $"Preview unavailable: {reason}";
            GalleryPreviewDetailsLabel.Text = $"{post.SourceId} · #{post.Id} · {post.DimensionsText} · {post.FileExtension.ToUpperInvariant()} · {post.FileSizeText}";
            RenderGalleryPostTags(post);
            GalleryStatusLabel.Text = $"Preview failed: {reason}";
        }
    }

    private void RenderGalleryPostTags(GalleryPost post)
    {
        GalleryPreviewTagsPanel.Children.Clear();
        foreach (var tag in post.Tags
                     .Where(value => !string.IsNullOrWhiteSpace(value))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var alreadyIncluded = _gallerySelectedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            var alreadyExcluded = _galleryExcludedTags.Contains(tag, StringComparer.OrdinalIgnoreCase);
            var chip = new Button
            {
                Content = tag,
                Padding = new Thickness(7, 3),
                Margin = new Thickness(2),
                MinHeight = 25,
                FontSize = 10,
                Background = new SolidColorBrush(Color.Parse(
                    alreadyIncluded ? "#244A38" : alreadyExcluded ? "#4A292D" : "#303640")),
                Foreground = new SolidColorBrush(Color.Parse(
                    alreadyIncluded ? "#A7E3BC" : alreadyExcluded ? "#F0B8B8" : "#D8DDE7")),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5),
            };
            ToolTip.SetTip(chip, alreadyIncluded
                ? $"Already included: {tag}"
                : alreadyExcluded ? $"Currently excluded: {tag}" : $"Add '{tag}' to included search tags");
            chip.Click += (_, _) =>
            {
                AddGalleryTag(tag);
                RenderGalleryPostTags(post);
            };
            GalleryPreviewTagsPanel.Children.Add(chip);
        }
    }

    private static bool IsTransientGalleryHttpFailure(HttpRequestException exception)
    {
        if (exception.StatusCode is null) return true;
        var statusCode = (int)exception.StatusCode.Value;
        return statusCode is 408 or 429 || statusCode >= 500;
    }

    private static async Task<byte[]> ReadGalleryImageBytesAsync(
        Stream input, int maximumBytes, CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > maximumBytes)
                throw new InvalidDataException($"Image response exceeds {maximumBytes / 1024 / 1024} MB.");
            await memory.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (memory.Length == 0)
            throw new InvalidDataException("The image server returned an empty response.");
        return memory.ToArray();
    }

    private static bool LooksLikeHtmlResponse(byte[] bytes)
    {
        var prefix = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 512))
            .TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return prefix.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("<", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("{", StringComparison.OrdinalIgnoreCase) ||
               prefix.StartsWith("[", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ChooseGalleryDestinationAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Choose gallery download folder", AllowMultiple = false });
        var path = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        _galleryDestination = path;
        PersistGalleryDestination(path);
        GalleryDestinationButton.Content = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        XBrowserDestinationLabel.Text = path;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        GalleryStatusLabel.Text = $"Download folder indexed · {_localGalleryFileIndex.Count:N0} local images";
    }

    private async Task<bool> EnsureGalleryDestinationAsync()
    {
        if (!string.IsNullOrWhiteSpace(_galleryDestination)) return true;
        await ChooseGalleryDestinationAsync();
        return !string.IsNullOrWhiteSpace(_galleryDestination);
    }

    private async Task EnsureLocalGalleryFileIndexAsync(bool forceRefresh = false, bool reloadThumbnails = false)
    {
        var directory = _galleryDestination;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return;

        if (!forceRefresh &&
            string.Equals(_localGalleryIndexedDirectory, directory, StringComparison.OrdinalIgnoreCase))
            return;

        if (!forceRefresh &&
            string.Equals(_localGalleryIndexBuildingDirectory, directory, StringComparison.OrdinalIgnoreCase))
        {
            await _localGalleryIndexRefreshTask;
            return;
        }

        _localGalleryIndexBuildingDirectory = directory;
        var refreshTask = Task.Run(() => LocalGalleryFileIndex.Build(directory));
        _localGalleryIndexRefreshTask = refreshTask;
        try
        {
            var index = await refreshTask;
            // A forced refresh can supersede an earlier build for the same destination.
            if (!ReferenceEquals(_localGalleryIndexRefreshTask, refreshTask) ||
                !string.Equals(_galleryDestination, directory, StringComparison.OrdinalIgnoreCase))
                return;

            var previousLocalPaths = _galleryPosts.ToDictionary(
                preview => preview, preview => preview.LocalFilePath);
            _localGalleryFileIndex = index;
            _localGalleryIndexedDirectory = directory;
            foreach (var preview in _galleryPosts)
                ApplyLocalGalleryFile(preview);
            var localAssignmentsChanged = _galleryPosts.Any(preview =>
                !string.Equals(previousLocalPaths[preview], preview.LocalFilePath, StringComparison.OrdinalIgnoreCase));
            if (reloadThumbnails && localAssignmentsChanged)
                RestartGalleryThumbnailPipeline();
        }
        finally
        {
            if (ReferenceEquals(_localGalleryIndexRefreshTask, refreshTask))
                _localGalleryIndexBuildingDirectory = null;
        }
    }

    private void RestartGalleryThumbnailPipeline()
    {
        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailsCancellation?.Dispose();
        _galleryThumbnailsCancellation = new CancellationTokenSource();
        _galleryThumbnailGeneration++;
        _galleryThumbnailBatchLoading = false;
        _galleryThumbnailRestoreLoading = false;
        _galleryThumbnailBitmapCache.Clear();
        foreach (var item in _galleryPosts)
        {
            item.ReleaseThumbnail();
            item.ThumbnailLoaded = false;
            item.ThumbnailFailed = false;
        }

        _galleryThumbnailItems = _galleryPosts.ToArray();
        _galleryThumbnailNextIndex = 0;
        _galleryThumbnailViewportPrioritySeen.Clear();
        _ = LoadNextGalleryThumbnailBatchAsync();
    }

    private void ApplyLocalGalleryFile(GalleryPostPreview preview)
    {
        if (_localGalleryFileIndex.TryGet(
                preview.Post.SourceId, preview.Post.Id, out var file))
        {
            preview.SetLocalFile(file);
            preview.SetDownloadState(
                file.IsSample ? GalleryDownloadState.ReducedQuality : GalleryDownloadState.Done,
                message: file.IsSample ? "Local sample file · original is not present" : "Already downloaded · using local file");
        }
        else
        {
            var hadLocalFile = preview.HasLocalFile;
            preview.SetLocalFile(null);
            if (hadLocalFile)
                preview.SetDownloadState(GalleryDownloadState.None);
        }
    }

    private void InvalidateLocalGalleryFile(GalleryPostPreview preview)
    {
        var stem = $"{preview.Post.SourceId}_{preview.Post.Id}";
        _localGalleryFileIndex.Remove(preview.Post.SourceId, preview.Post.Id);
        _downloadAllExistingTargets?.Remove(stem);
        _downloadAllExistingTargets?.Remove(stem + GalleryFileNaming.SampleSuffix);
        preview.SetLocalFile(null);
        preview.SetDownloadState(GalleryDownloadState.None);
    }

    private async Task EnqueueSelectedGalleryPostAsync()
    {
        if (_gallerySearchInProgress) { GalleryStatusLabel.Text = "Wait until the gallery finishes loading before starting downloads"; return; }
        var selectedPreviews = GalleryResultsList.SelectedItems?.OfType<GalleryPostPreview>().ToArray() ?? [];
        if (selectedPreviews.Length == 0 && GalleryResultsList.SelectedItem is GalleryPostPreview current)
            selectedPreviews = [current];
        if (selectedPreviews.Length == 0) { GalleryStatusLabel.Text = "Select one or more gallery posts"; return; }
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        foreach (var preview in selectedPreviews) ApplyLocalGalleryFile(preview);
        var extensionAllowed = selectedPreviews.Where(preview => IsDownloadExtensionAllowed(preview.Post)).ToArray();
        var ignored = selectedPreviews.Length - extensionAllowed.Length;
        var missing = extensionAllowed.Where(preview => !preview.HasLocalFile).Select(preview => preview.Post).ToArray();
        if (missing.Length == 0)
        {
            GalleryStatusLabel.Text = $"No new downloads · {selectedPreviews.Length - ignored - missing.Length:N0} already local · {ignored:N0} ignored by extension filter";
            return;
        }
        var added = await _galleryQueue.EnqueueAsync(missing, _galleryDestination!);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Queued {added:N0} images · {selectedPreviews.Length - ignored - missing.Length:N0} already local · {ignored:N0} ignored by extension filter";
        await ResumeGalleryDownloadsAsync();
    }

    private static async Task<GallerySearchPage> SearchGalleryPageWithRetriesAsync(
        IGallerySourceProvider provider,
        GallerySearchRequest request)
    {
        const int maxAttempts = 3;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                return await provider.SearchAsync(request);
            }
            catch (HttpRequestException ex) when (IsTransientGalleryHttpFailure(ex) && attempt < maxAttempts)
            {
                lastError = ex;
            }
            catch (IOException ex) when (attempt < maxAttempts)
            {
                lastError = ex;
            }
            catch (TimeoutException ex) when (attempt < maxAttempts)
            {
                lastError = ex;
            }
            catch (TaskCanceledException ex) when (attempt < maxAttempts)
            {
                // HttpClient timeouts are retryable; user cancellation is not used by this scan.
                lastError = ex;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(750 * attempt));
        }

        throw new IOException(
            $"Could not read page {request.Page} from {provider.DisplayName} after {maxAttempts} attempts.",
            lastError);
    }

    private async Task EnqueueGalleryResultsAsync()
    {
        if (_gallerySearchInProgress) { GalleryStatusLabel.Text = "Wait until the gallery finishes loading before building the download list"; return; }
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);

        var providers = GetSelectedGalleryProviders();
        if (providers.Count == 0)
        {
            GalleryStatusLabel.Text = "Select at least one gallery source";
            return;
        }

        if (!int.TryParse(GalleryDownloadStartPageInput.Text, out var startPage) || startPage < 1 || startPage > 100_000)
        {
            GalleryStatusLabel.Text = "Start page must be between 1 and 100000";
            return;
        }
        if (!int.TryParse(GalleryDownloadImageLimitInput.Text, out var imageLimit) || imageLimit < 0 || imageLimit > 1_000_000)
        {
            GalleryStatusLabel.Text = "Image limit must be between 0 and 1000000 (0 means all)";
            return;
        }
        if (!int.TryParse(GalleryDownloadPageLimitInput.Text, out var requestedPageLimit) ||
            requestedPageLimit < 0 || requestedPageLimit > 100_000)
        {
            GalleryStatusLabel.Text = "Page limit must be between 0 and 100000 (0 = automatic, up to 2500 pages)";
            return;
        }

        const int pageSize = 100;
        const int safetyMaxPages = GallerySearchSafetyPageLimit;
        var maxPages = requestedPageLimit == 0 ? safetyMaxPages : requestedPageLimit;
        var allPosts = new List<GalleryPost>(imageLimit > 0 ? Math.Min(imageLimit, 10_000) : 4096);
        var seen = new HashSet<(string SourceId, long Id)>();
        var query = BuildGalleryQuery();
        var scanComplete = true;
        var scanWarnings = new List<string>();

        GalleryDownloadAllButton.IsEnabled = false;
        try
        {
            foreach (var provider in providers)
            {
                var stopSource = false;
                var reachedPageLimit = false;
                for (var firstPageNumber = startPage;
                     firstPageNumber < startPage + maxPages && !stopSource;
                     firstPageNumber += GallerySearchPageConcurrency)
                {
                    if (imageLimit > 0 && allPosts.Count >= imageLimit) break;

                    var pageNumbers = Enumerable.Range(firstPageNumber, GallerySearchPageConcurrency)
                        .Where(pageNumber => pageNumber < startPage + maxPages)
                        .ToArray();
                    GalleryStatusLabel.Text =
                        $"Building list · {provider.DisplayName} · pages {pageNumbers[0]}–{pageNumbers[^1]} · " +
                        $"{allPosts.Count:N0}/{(imageLimit == 0 ? "all" : imageLimit.ToString("N0"))} collected…";

                    GallerySearchPage[] pageBatch;
                    try
                    {
                        pageBatch = await Task.WhenAll(pageNumbers.Select(pageNumber =>
                            SearchGalleryPageWithRetriesAsync(
                                provider, new GallerySearchRequest(query, pageNumber, pageSize))));
                    }
                    catch (Exception ex)
                    {
                        // Do not jump over a failed page. Keep complete earlier batches for review.
                        scanComplete = false;
                        scanWarnings.Add($"{provider.DisplayName}, pages {pageNumbers[0]}–{pageNumbers[^1]}: {ex.Message}");
                        break;
                    }

                    for (var pageIndex = 0; pageIndex < pageBatch.Length; pageIndex++)
                    {
                        var page = pageBatch[pageIndex];
                        foreach (var post in page.Posts)
                        {
                            if (seen.Add((post.SourceId, post.Id)))
                                allPosts.Add(post);
                            if (imageLimit > 0 && allPosts.Count >= imageLimit) break;
                        }

                        if ((imageLimit > 0 && allPosts.Count >= imageLimit) ||
                            !page.HasMore || page.Posts.Count == 0)
                        {
                            stopSource = true;
                            break;
                        }
                    }

                    if (!stopSource && firstPageNumber + pageNumbers.Length >= startPage + maxPages &&
                        pageBatch[^1].HasMore)
                        reachedPageLimit = true;
                }

                if (reachedPageLimit)
                {
                    scanComplete = false;
                    scanWarnings.Add(requestedPageLimit == 0
                        ? $"{provider.DisplayName}: safety limit reached ({maxPages:N0} pages from start page)"
                        : $"{provider.DisplayName}: requested page limit reached ({maxPages:N0} pages)");
                }
            }

            // Present the complete manifest before changing the persistent queue.
            var alreadyQueuedKeys = _galleryQueue.Items
                .Select(item => (item.SourceId, item.PostId))
                .ToHashSet();
            var alreadyQueued = allPosts.Count(post => alreadyQueuedKeys.Contains((post.SourceId, post.Id)));
            var localCount = allPosts.Count(post =>
                !alreadyQueuedKeys.Contains((post.SourceId, post.Id)) &&
                _localGalleryFileIndex.TryGet(post.SourceId, post.Id, out _));
            var newCandidates = Math.Max(0, allPosts.Count - alreadyQueued - localCount);
            var sourceBreakdown = allPosts
                .GroupBy(post => post.SourceId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => $"{group.Key}: {group.Count():N0} unique")
                .ToArray();
            var confirmation = await ShowGalleryQueueConfirmationAsync(
                allPosts.Count, alreadyQueued, localCount, newCandidates, sourceBreakdown, startPage, maxPages,
                requestedPageLimit > 0, scanComplete, scanWarnings);
            if (!confirmation)
            {
                GalleryStatusLabel.Text = $"List preview cancelled · {allPosts.Count:N0} collected · queue unchanged";
                return;
            }

            var allowedPosts = allPosts.Where(IsDownloadExtensionAllowed).ToArray();
            var ignoredByExtension = allPosts.Count - allowedPosts.Length;
            var missingPosts = allowedPosts.Where(post =>
                !_localGalleryFileIndex.TryGet(post.SourceId, post.Id, out _)).ToArray();
            var added = missingPosts.Length == 0
                ? 0
                : await _galleryQueue.EnqueueAsync(missingPosts, _galleryDestination!);
            RefreshGalleryQueueView();
            GalleryStatusLabel.Text = scanWarnings.Count > 0
                ? $"Partial list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · stopped at source page errors"
                : scanComplete
                    ? $"List added · {allPosts.Count:N0} unique · {localCount:N0} already local · {ignoredByExtension:N0} ignored by extension · {alreadyQueued:N0} already queued · {added:N0} new · downloads not started"
                    : requestedPageLimit > 0
                        ? $"Limited list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · stopped at {maxPages:N0} pages per source"
                        : $"Partial list added · {allPosts.Count:N0} unique · {localCount:N0} already local · {added:N0} queued · safety limit reached";
            MainTabs.SelectedIndex = 2;
        }
        catch (Exception ex)
        {
            GalleryStatusLabel.Text = $"List building failed · {allPosts.Count:N0} collected but not queued: {ex.Message}";
        }
        finally
        {
            GalleryDownloadAllButton.IsEnabled = true;
        }
    }

    private async Task<bool> ShowGalleryQueueConfirmationAsync(
        int uniqueCount,
        int alreadyQueued,
        int alreadyLocal,
        int newCandidates,
        IReadOnlyList<string> sourceBreakdown,
        int startPage,
        int maxPagesPerSource,
        bool userSelectedPageLimit,
        bool scanComplete,
        IReadOnlyList<string> scanWarnings)
    {
        var dialog = new Window
        {
            Title = "Review download list",
            Width = 560,
            Height = 470,
            MinWidth = 480,
            MinHeight = 400,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#1C1F25")),
            Foreground = new SolidColorBrush(Color.Parse("#E8EAF0"))
        };

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = scanComplete
                ? "Download list is ready"
                : userSelectedPageLimit ? "Limited download list is ready" : "Partial download list is ready",
            FontSize = 18,
            FontWeight = FontWeight.Bold
        });
        content.Children.Add(new TextBlock
        {
            Text = $"Start page: {startPage:N0}\nPage depth per source: {(userSelectedPageLimit ? maxPagesPerSource.ToString("N0") : "until end / safety cap")}\nUnique posts collected: {uniqueCount:N0}\nAlready present in queue: {alreadyQueued:N0}\nAlready available locally: {alreadyLocal:N0}\nNew queue candidates: {newCandidates:N0}",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = "By source",
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#AAB0BC"))
        });
        var sourceList = new StackPanel { Spacing = 5 };
        foreach (var source in sourceBreakdown)
            sourceList.Children.Add(new TextBlock { Text = source, FontSize = 12 });
        content.Children.Add(sourceList);
        content.Children.Add(new TextBlock
        {
            Text = "SHA-256 content duplicates are checked when the file is downloaded. Posts already in the queue are counted above. No downloads will start automatically.",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9299A6")),
            TextWrapping = TextWrapping.Wrap
        });
        if (!scanComplete)
        {
            content.Children.Add(new TextBlock
            {
                Text = scanWarnings.Count > 0
                    ? "One or more source pages could not be read after retries. Complete pages collected before the error are preserved; later pages for the affected source were not skipped."
                    : userSelectedPageLimit
                        ? "The requested page limit was reached for at least one source. Results beyond this depth were not scanned."
                        : "Warning: at least one source reached the safety limit. This list may be incomplete.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#F0C080")),
                TextWrapping = TextWrapping.Wrap
            });

            foreach (var warning in scanWarnings.Take(5))
                content.Children.Add(new TextBlock
                {
                    Text = warning,
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Color.Parse("#D0A8A8")),
                    TextWrapping = TextWrapping.Wrap
                });
        }

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 100 };
        cancel.Click += (_, _) => dialog.Close(false);
        var confirm = new Button { Content = "Add to queue", MinWidth = 120, IsDefault = true };
        confirm.Click += (_, _) => dialog.Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        content.Children.Add(buttons);
        dialog.Content = new ScrollViewer { Content = content };
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task ChangeGalleryQueueOrderAsync()
    {
        if (_isApplyingQueueOrder) return;
        var order = GalleryQueueOrderComboBox.SelectedIndex switch
        {
            1 => GalleryDownloadOrder.NewestFirst,
            2 => GalleryDownloadOrder.PostIdAscending,
            3 => GalleryDownloadOrder.PostIdDescending,
            _ => GalleryDownloadOrder.OldestFirst
        };
        await _galleryQueueInitialization;
        await _galleryQueue.SetOrderAsync(order);
        var label = GalleryQueueOrderComboBox.SelectedIndex switch
        {
            1 => "newest first · from end",
            2 => "post ID ascending",
            3 => "post ID descending",
            _ => "oldest first"
        };
        GalleryQueueFooterLabel.Text = $"Queue order saved · {label}";
    }

    private async Task ResumeGalleryDownloadsAsync()
    {
        if (_downloadAllRunning)
        {
            GalleryStatusLabel.Text = "Pause Download all before starting the persistent queue";
            return;
        }
        if (_gallerySearchInProgress) { GalleryStatusLabel.Text = "Wait until the gallery finishes loading before starting downloads"; return; }
        await _galleryQueueInitialization;
        if (_galleryDownloadRunning) return;
        _galleryDownloadCancellation?.Dispose();
        _galleryDownloadCancellation = new CancellationTokenSource();
        _galleryDownloadRunning = true;
        UpdateGalleryQueueControlState();
        GalleryStatusLabel.Text = "Downloading queued posts…";
        var queueCompletedAnyItem = false;
        try
        {
            var completedSinceQueueRefresh = 0;
            var progress = new Progress<GalleryDownloadProgress>(value =>
            {
                GalleryQueueCurrentLabel.Text = value.SourceId is null
                    ? "Preparing download…"
                    : $"{value.SourceId} · post #{value.PostId}";
                GalleryQueueSpeedLabel.Text = FormatTransferRate(value.BytesPerSecond);
                var total = value.TotalBytes.GetValueOrDefault();
                GalleryQueueProgressBar.IsIndeterminate = total <= 0;
                GalleryQueueProgressBar.Value = total > 0
                    ? Math.Clamp(value.BytesReceived * 100d / total, 0d, 100d)
                    : 0;
                var concurrency = value.SourceId is null
                    ? (Current: 0, Maximum: 0, Active: 0)
                    : _galleryQueue.GetConcurrencyStatus(value.SourceId);
                var concurrencyText = concurrency.Maximum > 0
                    ? $" · {concurrency.Active}/{concurrency.Current} active (max {concurrency.Maximum})"
                    : string.Empty;
                GalleryQueueProgressDetailLabel.Text = (total > 0
                    ? $"{FormatByteCount(value.BytesReceived)} / {FormatByteCount(total)}"
                    : $"{FormatByteCount(value.BytesReceived)} downloaded") + concurrencyText;
                if (value.IsCompleted)
                {
                    queueCompletedAnyItem = true;
                    if (++completedSinceQueueRefresh >= 50)
                    {
                        completedSinceQueueRefresh = 0;
                        RefreshGalleryQueueView();
                    }
                }
            });

            // Every provider has its own adaptive request budget, so independent queues can run together.
            await Task.WhenAll(_galleryProviders.Providers.Select(provider =>
                _galleryQueue.ProcessPendingAsync(provider, _galleryDownloadCancellation.Token, progress)));
            GalleryStatusLabel.Text = "Download queue completed";
        }
        catch (OperationCanceledException) { GalleryStatusLabel.Text = "Download queue paused"; }
        catch (Exception ex) { GalleryStatusLabel.Text = $"Queue failed: {ex.Message}"; }
        finally
        {
            _galleryDownloadRunning = false;
            _galleryDownloadCancellation?.Dispose();
            _galleryDownloadCancellation = null;
            RefreshGalleryQueueView();
            if (queueCompletedAnyItem)
                await EnsureLocalGalleryFileIndexAsync(forceRefresh: true, reloadThumbnails: true);
        }
    }

    private void PauseGalleryDownloads()
    {
        _galleryDownloadCancellation?.Cancel();
        GalleryStatusLabel.Text = "Pausing download queue…";
    }

    private async Task RemoveSelectedGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        var selected = GalleryQueueList.SelectedItems?.OfType<GalleryDownloadQueueItem>().ToArray() ?? [];
        if (selected.Length == 0) { GalleryStatusLabel.Text = "Select queue items to remove"; return; }
        var removed = await _galleryQueue.RemoveAsync(selected.Select(x => (x.SourceId, x.PostId)));
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Removed {removed} queue item(s)";
    }

    private async Task ClearCompletedGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        var completed = _galleryQueue.Items
            .Where(x => x.Status == GalleryDownloadStatus.Completed)
            .Select(x => (x.SourceId, x.PostId)).ToArray();
        var removed = await _galleryQueue.RemoveAsync(completed);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Removed {removed} completed item(s)";
    }

    private async Task ClearAllGalleryQueueItemsAsync()
    {
        await _galleryQueueInitialization;
        _galleryDownloadCancellation?.Cancel();
        while (_galleryDownloadRunning) await Task.Delay(50);
        var removed = await _galleryQueue.ClearAsync();
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Queue cleared · removed {removed} item(s)";
        GalleryQueueCurrentLabel.Text = "Waiting for downloads";
        GalleryQueueSpeedLabel.Text = "0 B/s";
        GalleryQueueProgressBar.Value = 0;
        GalleryQueueProgressDetailLabel.Text = "No active file";
    }

    private async Task RetryFailedGalleryDownloadsAsync()
    {
        await _galleryQueueInitialization;
        if (!await EnsureGalleryDestinationAsync()) return;
        var failed = _galleryQueue.Items
            .Where(x => x.Status is global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Failed
                or global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Unavailable)
            .Select(x => x.Post)
            .ToArray();
        if (failed.Length == 0) { GalleryStatusLabel.Text = "No failed or unavailable downloads to retry"; return; }
        var added = await _galleryQueue.EnqueueAsync(failed, _galleryDestination!);
        RefreshGalleryQueueView();
        GalleryStatusLabel.Text = $"Retrying {added} failed / unavailable posts";
        await ResumeGalleryDownloadsAsync();
    }

    private void RefreshGalleryQueueView()
    {
        var items = _galleryQueue.Items;
        GalleryQueueList.ItemsSource = items;
        var pending = items.Count(x => x.Status is global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Pending or global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Downloading);
        var completed = items.Count(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Completed);
        var failed = items.Count(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Failed);
        var unavailable = items.Count(x => x.Status == global::PictureMobver.Infrastructure.Downloads.GalleryDownloadStatus.Unavailable);
        GalleryQueueSummaryLabel.Text = $"{pending} pending · {completed} completed · {failed} failed · {unavailable} unavailable";
        GalleryInlineQueueSummaryLabel.Text = $"{pending} pending · {completed} completed · {failed} failed · {unavailable} unavailable";
        GalleryQueueFooterLabel.Text = $"{items.Count} total · {completed + failed + unavailable} processed · queue is saved automatically";
        UpdateGalleryQueueControlState();
    }

    private IReadOnlyList<IGallerySourceProvider> GetSelectedGalleryProviders() =>
        _galleryProviders.Providers
            .Where(provider => _selectedGallerySourceIds.Contains(provider.SourceId))
            .OrderBy(provider => provider.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private IGallerySourceProvider GetSelectedGalleryProvider() =>
        GetSelectedGalleryProviders().FirstOrDefault()
        ?? throw new InvalidOperationException("Select at least one gallery source.");

    private void ApplyUiScale(double scale)
    {
        if (_updatingUiScale) return;
        _updatingUiScale = true;
        try
        {
            scale = Math.Clamp(scale, 0.8, 1.2);
            MainTabsScaleHost.LayoutTransform = new ScaleTransform(scale, scale);
            UiScaleLocalSlider.Value = scale;
            UiScaleGallerySlider.Value = scale;
            UiScaleDownloadsSlider.Value = scale;
        }
        finally { _updatingUiScale = false; }
    }

    private static string FormatByteCount(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.0} {units[unit]}";
    }

    private static string FormatTransferRate(double bytesPerSecond) =>
        $"{FormatByteCount((long)Math.Max(0, bytesPerSecond))}/s";

    private async Task ChooseSource()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose source folder" });
        var path = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        _source = path;
        SourceLabel.Text = path;
        await Scan();
    }

    private async Task AddDestination()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose destination folder" });
        var path = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path) || _destinations.Any(d => string.Equals(d.DirectoryPath, path, StringComparison.OrdinalIgnoreCase))) return;
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var destination = new SortDestination(string.IsNullOrEmpty(name) ? path : name, path);
        _destinations.Add(destination);
        var button = new Button { Content = destination.Name, MinHeight = 44, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        button.Click += async (_, _) =>
        {
            SetActiveDestination(destination);
            await SortCurrent(destination);
        };
        _destinationButtons.Add(button);
        DestinationButtons.Children.Add(button);
        if (_activeDestination is null) SetActiveDestination(destination);
        StatusLabel.Text = $"Added {path}";
    }

    private async Task Scan()
    {
        if (_source is null) return;
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _scanCancellation = new CancellationTokenSource();
        var token = _scanCancellation.Token;
        _previewCancellation?.Cancel();
        _images.Clear();
        _index = 0;
        ClearPreview();
        QueueLabel.Text = "Scanning…";
        StatusLabel.Text = "Enumerating images…";
        OpenSourceButton.IsEnabled = RescanButton.IsEnabled = false;
        _activeSourceId = $"local-folder:{Path.GetFullPath(_source)}";
        var request = new ImageSourceRequest(_activeSourceId, _source, Recursive: true);
        var pending = new List<ImageFile>(ScanBatchSize);
        var total = 0;

        try
        {
            await Task.Run(async () =>
            {
                await foreach (var asset in _catalog.ExecuteAsync(request, token).ConfigureAwait(false))
                {
                    pending.Add(new ImageFile(asset.LocalPath!, asset.SizeBytes ?? 0, asset.LastModified?.UtcDateTime ?? DateTime.MinValue));
                    if (pending.Count < ScanBatchSize) continue;
                    var batch = pending.ToArray();
                    pending.Clear();
                    total += batch.Length;
                    await Dispatcher.UIThread.InvokeAsync(() => AppendBatch(batch));
                }

                if (pending.Count > 0)
                {
                    var batch = pending.ToArray();
                    total += batch.Length;
                    await Dispatcher.UIThread.InvokeAsync(() => AppendBatch(batch));
                }
            }, token);

            StatusLabel.Text = $"Scan complete · {total:N0} images";
            QueueLabel.Text = $"{total:N0} images";
            await RefreshDuplicateHighlightsAsync();
        }
        catch (OperationCanceledException) { StatusLabel.Text = "Scan cancelled"; }
        catch (Exception ex) { StatusLabel.Text = $"Scan failed: {ex.Message}"; }
        finally
        {
            OpenSourceButton.IsEnabled = RescanButton.IsEnabled = true;
            UpdateControls();
        }
    }

    private void AppendBatch(IReadOnlyList<ImageFile> batch)
    {
        var wasEmpty = _images.Count == 0;
        foreach (var image in batch) _images.Add(image);
        QueueLabel.Text = $"{_images.Count:N0} images loaded…";
        if (wasEmpty && _images.Count > 0)
        {
            _index = 0;
            ImageList.SelectedIndex = 0;
            _ = ShowImage();
        }
    }

    private async Task SortCurrent(SortDestination destination, SortMode? modeOverride = null)
    {
        if (_images.Count == 0 || _index < 0 || _index >= _images.Count) return;
        if (_sortInProgress) return;
        var item = _images[_index];
        _sortInProgress = true;
        UpdateControls();
        try
        {
            var mode = modeOverride ?? (ModeComboBox.SelectedIndex == 1 ? SortMode.Copy : SortMode.Move);
            var operation = await Task.Run(() => _sorter.Sort(item.FullPath, destination.DirectoryPath, mode));
            _undo.Push(operation);
            _previewCancellation?.Cancel();
            if (mode == SortMode.Move)
            {
                _images.RemoveAt(_index);
                _index = Math.Min(_index, Math.Max(0, _images.Count - 1));
            }
            else _index = Math.Min(_index + 1, _images.Count - 1);

            QueueLabel.Text = $"{_images.Count:N0} images remaining";
            if (_images.Count == 0) ClearPreview();
            else { ImageList.SelectedIndex = _index; _ = ShowImage(); }
            StatusLabel.Text = $"{mode}: {item.FileName} → {destination.Name}";
        }
        catch (Exception ex) { StatusLabel.Text = $"Sort failed: {ex.Message}"; }
        finally { _sortInProgress = false; UpdateControls(); }
    }

    private void SetActiveDestination(SortDestination destination)
    {
        _activeDestination = destination;
        for (var i = 0; i < _destinations.Count && i < _destinationButtons.Count; i++)
        {
            var isActive = ReferenceEquals(_destinations[i], destination);
            _destinationButtons[i].Content = isActive ? $"✓ {_destinations[i].Name}" : _destinations[i].Name;
        }
        StatusLabel.Text = $"Active destination: {destination.Name}";
    }

    private async void HandleWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // Do not steal navigation/editing keys while the user is typing in a control.
        if (SearchBox.IsKeyboardFocusWithin ||
            ModeComboBox.IsKeyboardFocusWithin ||
            GalleryTagInput.IsKeyboardFocusWithin ||
            GalleryNegativeTagInput.IsKeyboardFocusWithin ||
            GalleryTagSuggestions.IsKeyboardFocusWithin ||
            GalleryNegativeTagSuggestions.IsKeyboardFocusWithin ||
            GallerySearchBox.IsKeyboardFocusWithin ||
            GalleryDownloadStartPageInput.IsKeyboardFocusWithin ||
            GalleryDownloadImageLimitInput.IsKeyboardFocusWithin ||
            GalleryTagSuggestions.IsKeyboardFocusWithin)
            return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Z)
        {
            e.Handled = true;
            await Undo();
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                e.Handled = true;
                Navigate(-1);
                break;
            case Key.Right:
                e.Handled = true;
                Navigate(1);
                break;
            case Key.C:
                e.Handled = true;
                if (_activeDestination is not null)
                    await SortCurrent(_activeDestination, SortMode.Copy);
                else
                    StatusLabel.Text = "Choose a destination folder first";
                break;
            case Key.M:
                e.Handled = true;
                if (_activeDestination is not null)
                    await SortCurrent(_activeDestination, SortMode.Move);
                else
                    StatusLabel.Text = "Choose a destination folder first";
                break;
            case Key.Enter:
                if (_activeDestination is not null)
                {
                    e.Handled = true;
                    await SortCurrent(_activeDestination);
                }
                break;
        }
    }

    private void OpenRetouchWindow()
    {
        var selectedImage = ImageList.SelectedItem as ImageFile;
        if (selectedImage is null && _index >= 0 && _index < _images.Count)
            selectedImage = _images[_index];

        if (selectedImage is null)
        {
            StatusLabel.Text = "Select an image in the local image library before opening Retouch";
            return;
        }

        try
        {
            var imagePath = selectedImage.FullPath;
            new RetouchWindow(imagePath).Show(this);
            StatusLabel.Text = $"Retouch opened · {Path.GetFileName(imagePath)}";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"Could not open Retouch: {ex.Message}";
        }
    }

    private void Navigate(int delta)
    {
        if (_images.Count == 0) return;
        _index = Math.Clamp(_index + delta, 0, _images.Count - 1);
        ImageList.SelectedIndex = _index;
        _ = ShowImage();
    }

    private async Task Undo()
    {
        if (!_undo.TryPeek(out var operation)) return;
        if (_sortInProgress) return;
        _sortInProgress = true;
        UpdateControls();
        try
        {
            await Task.Run(() => _sorter.Undo(operation));
            _undo.Pop();
            if (operation.Mode == SortMode.Move)
            {
                var info = new FileInfo(operation.SourcePath);
                _images.Insert(Math.Clamp(_index, 0, _images.Count), new ImageFile(operation.SourcePath, info.Length, info.LastWriteTimeUtc));
            }
            _index = Math.Clamp(_index, 0, Math.Max(0, _images.Count - 1));
            ImageList.SelectedIndex = _index;
            _ = ShowImage();
            StatusLabel.Text = "Last operation undone";
        }
        catch (Exception ex) { StatusLabel.Text = $"Undo failed: {ex.Message}"; }
        finally { _sortInProgress = false; UpdateControls(); }
    }

    private async Task ShowImage()
    {
        if (_images.Count == 0 || _index < 0 || _index >= _images.Count) { ClearPreview(); return; }
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = new CancellationTokenSource();
        var token = _previewCancellation.Token;
        var item = _images[_index];
        FileInfoLabel.Text = $"{item.FileName} · {item.SizeBytes / 1024d:N0} KB";
        StatusLabel.Text = $"{_index + 1:N0} / {_images.Count:N0}";

        try
        {
            var asset = new ImageAsset(item.FullPath, _activeSourceId ?? "local-folder:unknown", item.FileName,
                GetContentType(Path.GetExtension(item.FullPath)), item.SizeBytes, item.LastModifiedUtc, LocalPath: item.FullPath);
            var preview = await _previewProvider.LoadAsync(asset, 2560, 1600, token);
            if (token.IsCancellationRequested) return;
            var bitmap = CreateBitmap(preview);
            _bitmap?.Dispose();
            _bitmap = bitmap;
            PreviewImage.Source = bitmap;
            _ = PrefetchAdjacentAsync(_index + 1, token);
            _ = PrefetchAdjacentAsync(_index - 1, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ClearPreview(); StatusLabel.Text = $"Preview failed: {ex.Message}"; }
        UpdateControls();
    }

    private async Task PrefetchAdjacentAsync(int index, CancellationToken cancellationToken)
    {
        if (index < 0 || index >= _images.Count) return;
        var item = _images[index];
        var asset = new ImageAsset(item.FullPath, _activeSourceId ?? "local-folder:unknown", item.FileName,
            GetContentType(Path.GetExtension(item.FullPath)), item.SizeBytes, item.LastModifiedUtc, LocalPath: item.FullPath);
        try { await _previewProvider.LoadAsync(asset, 2560, 1600, cancellationToken); }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (InvalidDataException) { }
    }

    private static WriteableBitmap CreateBitmap(ImagePreview preview)
    {
        var bitmap = new WriteableBitmap(new PixelSize(preview.Width, preview.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var target = bitmap.Lock();
        var copyLength = preview.Width * 4;
        for (var y = 0; y < preview.Height; y++)
            Marshal.Copy(preview.Pixels, y * preview.RowBytes, IntPtr.Add(target.Address, y * target.RowBytes), copyLength);
        return bitmap;
    }

    private static string GetContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "application/octet-stream"
    };

    private void ClearPreview()
    {
        PreviewImage.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        FileInfoLabel.Text = "";
        UpdateControls();
    }

    private void UpdateControls()
    {
        PreviousButton.IsEnabled = _images.Count > 0 && _index > 0;
        SkipButton.IsEnabled = _images.Count > 0 && _index < _images.Count - 1;
        UndoButton.IsEnabled = _undo.Count > 0 && !_sortInProgress;
        RetouchButton.IsEnabled = _images.Count > 0 && !_sortInProgress;
        RetouchSelectedButton.IsEnabled = _images.Count > 0 && !_sortInProgress;
        DestinationButtons.IsEnabled = !_sortInProgress;
        ImageList.IsEnabled = !_sortInProgress;
        PreviousButton.IsEnabled &= !_sortInProgress;
        SkipButton.IsEnabled &= !_sortInProgress;
    }


    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == Window.WindowStateProperty &&
            WindowState == WindowState.Minimized)
        {
            Hide();
        }
    }

    public void CloseApplication()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailsCancellation?.Dispose();
        _galleryThumbnailBitmapCache.Clear();
        foreach (var item in _galleryPosts) item.Dispose();
        _galleryPreviewBitmap?.Dispose();
        _galleryDownloadCancellation?.Cancel();
        _galleryDownloadCancellation?.Dispose();
        _downloadAllCancellation?.Cancel();
        _downloadAllCancellation?.Dispose();
        _galleryThumbnailCache.Clear();
        _galleryTagSuggestionCancellation?.Cancel();
        _galleryTagSuggestionCancellation?.Dispose();
        _galleryNegativeTagSuggestionCancellation?.Cancel();
        _galleryNegativeTagSuggestionCancellation?.Dispose();
        _danbooruProvider.Dispose();
        _gelbooruProvider.Dispose();
        _e621Provider.Dispose();
        _yandereProvider.Dispose();
        _rule34Provider.Dispose();
        _ehentaiProvider.Dispose();
        _xProvider.Dispose();
        _bitmap?.Dispose();
        base.OnClosed(e);
    }


}
