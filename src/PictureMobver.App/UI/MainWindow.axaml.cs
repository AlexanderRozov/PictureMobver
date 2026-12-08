using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PictureMobver.App.Composition;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Retouch.Views;
using PictureMobver.Application.Catalog;
using PictureMobver.Application.Gallery;
using PictureMobver.App.ViewModels;
using PictureMobver.Application.Sources;
using PictureMobver.Core;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.Infrastructure.Duplicates;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using PictureMobver.Infrastructure.Gallery;

namespace PictureMobver.App;

public sealed partial class MainWindow : Window
{
    private const int ScanBatchSize = 128;
    private const int MaxGalleryPreviewItems = 100;
    private const int GalleryThumbnailBatchSize = 32;
    private const int LargeGalleryThumbnailThreshold = 10_000;
    private const int GallerySearchPageConcurrency = 4;
    private const int GallerySearchSafetyPageLimit = 2_500;
    private const int GalleryPreviewMaxAttempts = 3;
    private readonly LocalFolderImageSourceProvider _sourceProvider;
    private readonly StreamImageCatalog _catalog;
    private readonly IImagePreviewProvider _previewProvider;
    private readonly IFileSortService _sorter;
    private readonly SqliteDuplicateIndexRepository _duplicateRepository;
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
    private readonly XWebViewGalleryProvider _xProvider = new();
    private readonly DesktopComposition _desktopComposition;
    private readonly GalleryProviderSettingsStore _providerSettingsStore;
    private bool _updatingUiScale;
    private readonly HashSet<string> _selectedGallerySourceIds = new(StringComparer.OrdinalIgnoreCase) { "danbooru" };
    private readonly GallerySourceProviderRegistry _galleryProviders;
    private readonly GalleryDownloadQueue _galleryQueue;
    private readonly GalleryQueueViewModel _galleryQueueViewModel;
    private readonly GalleryDownloadOutcomeJournal _galleryOutcomeJournal;
    private readonly IMediaFileStore _mediaFileStore;
    private readonly ObservableCollection<GalleryPostPreview> _galleryPosts = [];
    private CancellationTokenSource? _galleryPreviewCancellation;
    private CancellationTokenSource? _galleryThumbnailsCancellation;
    private CancellationTokenSource? _galleryDownloadCancellation;
    private string? _galleryDestination;
    private GalleryImageViewerWindow? _sequentialGalleryViewer;
    private bool _xCollectionRunning;
    private bool _xBatchProcessing;
    private LocalGalleryFileIndex _localGalleryFileIndex = new();
    private string? _localGalleryIndexedDirectory;
    private string? _localGalleryIndexBuildingDirectory;
    private Task _localGalleryIndexRefreshTask = Task.CompletedTask;
    private int _galleryPage = 1;
    private bool _galleryHasMore;
    private bool _gallerySearchInProgress;
    private readonly AsyncPauseGate _galleryLoadingPauseGate = new();
    private bool _galleryDownloadRunning { get => _galleryQueueViewModel.IsProcessing; set => _galleryQueueViewModel.SetProcessing(value); }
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
    private readonly GalleryBrowserSessionStateStore _galleryBrowserStateStore;
    private GalleryBrowserSessionState _galleryBrowserState = new();
    private int? _galleryRestoreThumbnailCursor;
    private double _galleryRestoreScrollOffset;
    private bool _isRestoringGallerySession;
    private CancellationTokenSource? _galleryTagSuggestionCancellation;
    private CancellationTokenSource? _galleryNegativeTagSuggestionCancellation;

    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        ConfigureXBrowser();
        Closing += (_, e) =>
        {
            SaveGalleryBrowserState();
            if (_allowClose) return;
            e.Cancel = true;
            Hide();
        };
        _desktopComposition = DesktopComposition.Create(_xProvider);
        _providerSettingsStore = _desktopComposition.ProviderSettingsStore;
        _galleryBrowserStateStore = new GalleryBrowserSessionStateStore();
        _galleryBrowserState = _galleryBrowserStateStore.Load();
        if (_galleryBrowserState.SelectedSources.Count > 0)
        {
            _selectedGallerySourceIds.Clear();
            foreach (var sourceId in _galleryBrowserState.SelectedSources)
                _selectedGallerySourceIds.Add(sourceId);
        }
        _sourceProvider = _desktopComposition.SourceProvider;
        _catalog = _desktopComposition.Catalog;
        _previewProvider = _desktopComposition.PreviewProvider;
        _duplicateRepository = _desktopComposition.DuplicateRepository;
        _galleryQueue = _desktopComposition.GalleryQueue;
        _galleryOutcomeJournal = _desktopComposition.GalleryOutcomeJournal;
        _mediaFileStore = _desktopComposition.MediaFileStore;
        _postDownloader = _desktopComposition.PostDownloader;
        _sorter = _desktopComposition.FileSortService;
        _galleryProviders = _desktopComposition.GalleryProviders;
        _galleryQueueViewModel = new GalleryQueueViewModel(_galleryQueue);
        _downloadAllViewModel = new DownloadAllViewModel(
            ToggleDownloadAllAsync, PauseDownloadAll, StopDownloadAll);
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
        GalleryLoadingPauseButton.Click += (_, _) => ToggleGalleryLoadingPause();
        GalleryLargeResultThumbnailsCheckBox.IsChecked = _galleryBrowserState.AllowLargeResultThumbnails;
        GalleryBackgroundThumbnailsCheckBox.IsChecked = _galleryBrowserState.BackgroundThumbnailLoading;
        GalleryThumbnailConcurrencySlider.Value = Math.Clamp(_galleryBrowserState.ThumbnailConcurrency, 1, 8);
        GalleryThumbnailConcurrencyLabel.Text = $"{(int)GalleryThumbnailConcurrencySlider.Value} workers";
        GalleryLargeResultThumbnailsCheckBox.IsCheckedChanged += async (_, _) =>
        {
            SaveGalleryBrowserState();
            if (!_gallerySearchInProgress && _galleryPosts.Count > 0)
                await SearchGalleryAsync(true);
        };
        GalleryBackgroundThumbnailsCheckBox.IsCheckedChanged += (_, _) =>
        {
            SaveGalleryBrowserState();
            if (GalleryBackgroundThumbnailsCheckBox.IsChecked == true)
                _ = LoadNextGalleryThumbnailBatchAsync();
            else
                GalleryStatusLabel.Text = "Background thumbnail loading disabled · visible thumbnails remain enabled";
        };
        GalleryThumbnailConcurrencySlider.ValueChanged += (_, e) =>
        {
            GalleryThumbnailConcurrencyLabel.Text = $"{(int)Math.Round(e.NewValue)} workers";
            SaveGalleryBrowserState();
        };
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
        GalleryDownloadAllPagesButton.Click += async (_, _) => await _downloadAllViewModel.ToggleCommand.ExecuteAsync();
        GallerySequentialButton.Click += async (_, _) => await StartSequentialGalleryLoadingAsync();
        GallerySequentialStopButton.Click += (_, _) => StopSequentialGalleryLoadingFromPanel();
        GalleryDownloadAllStopButton.Click += async (_, _) => await _downloadAllViewModel.StopCommand.ExecuteAsync();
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
        if (_galleryBrowserState.IsPaused)
            _galleryLoadingPauseGate.Pause();
        UpdateGalleryLoadingPauseButton();
        _ = RestoreGalleryBrowserSessionAsync();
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
        // Stop the viewer before disposing the provider instances it may still be cancelling/awaiting.
        _sequentialGalleryViewer?.Close();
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
        _desktopComposition.Dispose();
        _xProvider.Dispose();
        _bitmap?.Dispose();
        base.OnClosed(e);
    }


}
