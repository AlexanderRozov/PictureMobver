using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PictureMobver.App.Configuration;
using PictureMobver.App.ViewModels;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Sources.XProvider;
using PictureMobver.Infrastructure.Sources.Pinterest;
using PictureMobver.Infrastructure.Sources.SiteWebView;
using System.Collections.ObjectModel;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Presenter for every gallery workflow: search aggregation, tag criteria, session restore,
/// thumbnails, preview, persistent queue, Download all, the sequential viewer, and the X/Pinterest browser capture bridges. It is split into feature partials; the Avalonia window is reduced to
/// composition, control lookup and lifecycle forwarding.
/// </summary>
internal sealed partial class GalleryController : IDisposable
{
    private const int GalleryThumbnailBatchSize = 32;
    private const int GallerySearchPageConcurrency = 4;
    private const int GallerySearchSafetyPageLimit = 2_500;

    private readonly GalleryView _view;
    private readonly Window _owner;
    private readonly Func<string, Task<string?>> _pickFolder;
    private readonly GalleryControllerServices _services;
    private readonly GalleryProviderSettingsStore _providerSettingsStore;
    private readonly XWebViewGalleryProvider _xProvider;
    private readonly PinterestWebViewGalleryProvider _pinterestWebViewProvider;
    private readonly SiteWebViewGalleryProvider _zerochanWebViewProvider;
    private readonly SiteWebViewGalleryProvider _rule34WebViewProvider;
    private readonly GallerySearchService _searchService;
    private readonly GalleryLocalTagService _galleryTags;

    private readonly GallerySourceProviderRegistry _galleryProviders;
    private readonly IGalleryDownloadQueue _galleryQueue;
    private readonly IGalleryDownloadOutcomeRecorder _outcomeJournal;
    private readonly IMediaFileStore _mediaFileStore;
    private readonly GalleryThumbnailCoordinator _thumbnailCoordinator;
    private readonly GalleryThumbnailAcquisitionService _thumbnailAcquisition;
    private readonly GalleryQueueViewModel _galleryQueueViewModel;

    private readonly ObservableCollection<GalleryPostPreview> _galleryPosts = [];
    // Complete search result set. The observable collection contains only items matching
    // the current live include/exclude filters, so changing filters can reveal older posts.
    private readonly List<GalleryPostPreview> _galleryDiscoveredPosts = [];
    private readonly AsyncPauseGate _galleryLoadingPauseGate = new();
    // Byte-bounded LRU: only disposable thumbnail/preview bytes live here; user originals never do.
    private readonly WeightedLruCache<string, byte[]> _galleryThumbnailCache =
        new(64L * 1024 * 1024);
    private readonly GalleryThumbnailBitmapLru _galleryThumbnailBitmapCache =
        new(128L * 1024 * 1024);
    private readonly GalleryThumbnailScheduler _thumbnailScheduler = new();
    private readonly GalleryBrowserNavigationState _browserNavigation;

    private List<GalleryPostPreview> _galleryThumbnailItems = [];
    private GallerySearchCriteria _criteria = GallerySearchCriteria.Empty;
    private GalleryBrowserSessionState _galleryBrowserState = new();
    private ILocalGalleryFileIndex _localGalleryFileIndex;
    private string? _localGalleryIndexedDirectory;
    private string? _localGalleryIndexBuildingDirectory;
    private Task _localGalleryIndexRefreshTask = Task.CompletedTask;
    private Task _galleryQueueInitialization = Task.CompletedTask;
    private ScrollViewer? _galleryResultsScrollViewer;
    private GalleryImageViewerWindow? _sequentialGalleryViewer;
    private string? _galleryDestination;
    private int _galleryPage
    {
        get => _browserNavigation.CurrentPage;
        set => _browserNavigation.SetPage(value);
    }
    private int _galleryThumbnailNextIndex
    {
        get => _thumbnailScheduler.NextIndex;
        set => _thumbnailScheduler.SetCursor(value);
    }
    private int _galleryThumbnailGeneration;
    private bool _galleryThumbnailBatchLoading;
    private bool _galleryThumbnailRestoreLoading;
    private bool _galleryThumbnailsSuppressedForLargeResult;
    private bool _gallerySearchInProgress;
    private bool _isSyncingGallerySelection;
    private bool _isApplyingQueueOrder;
    private bool _isRestoringGallerySession;
    private int? _galleryRestoreThumbnailCursor;
    private double _galleryRestoreScrollOffset;
    private Bitmap? _galleryPreviewBitmap;
    private CancellationTokenSource? _galleryPreviewCancellation;
    private CancellationTokenSource? _galleryThumbnailsCancellation;
    private CancellationTokenSource? _galleryDownloadCancellation;
    private CancellationTokenSource? _galleryTagSuggestionCancellation;
    private CancellationTokenSource? _galleryNegativeTagSuggestionCancellation;
    private CancellationTokenSource? _galleryLocalTagsCancellation;
    private CancellationTokenSource? _galleryLocalTagSuggestionsCancellation;
    private Guid? _selectedGalleryTagAssetId;
    private GalleryPostPreview? _selectedGalleryTagsPreview;

    public GalleryController(
        GalleryView view,
        Window owner,
        Func<string, Task<string?>> pickFolder,
        GalleryControllerServices services,
        XWebViewGalleryProvider xProvider,
        PinterestWebViewGalleryProvider pinterestWebViewProvider,
        SiteWebViewGalleryProvider zerochanWebViewProvider,
        SiteWebViewGalleryProvider rule34WebViewProvider)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _pickFolder = pickFolder ?? throw new ArgumentNullException(nameof(pickFolder));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _browserNavigation = _services.BrowserNavigation;
        _xProvider = xProvider ?? throw new ArgumentNullException(nameof(xProvider));
        _pinterestWebViewProvider = pinterestWebViewProvider ?? throw new ArgumentNullException(nameof(pinterestWebViewProvider));
        _zerochanWebViewProvider = zerochanWebViewProvider ?? throw new ArgumentNullException(nameof(zerochanWebViewProvider));
        _rule34WebViewProvider = rule34WebViewProvider ?? throw new ArgumentNullException(nameof(rule34WebViewProvider));

        _providerSettingsStore = services.ProviderSettingsStore;
        _galleryProviders = services.Providers;
        _localGalleryFileIndex = services.LocalGalleryFileIndexFactory.CreateEmpty();
        _galleryQueue = services.DownloadQueue;
        _outcomeJournal = services.OutcomeRecorder;
        _mediaFileStore = services.MediaFileStore;
        _thumbnailCoordinator = services.ThumbnailCoordinator;
        _thumbnailAcquisition = services.ThumbnailAcquisition;
        _searchService = services.SearchService;
        _galleryTags = services.LocalTags;
        _galleryQueueViewModel = new GalleryQueueViewModel(_galleryQueue);
        _downloadAllViewModel = new DownloadAllViewModel();

        _view.GalleryResultsList.ItemsSource = _galleryPosts;
    }

    private bool _galleryDownloadRunning
    {
        get => _galleryQueueViewModel.IsProcessing;
        set => _galleryQueueViewModel.SetProcessing(value);
    }

    /// <summary>Wires every gallery control to presenter behavior. Called once by the window.</summary>
    public void Attach()
    {
        _galleryBrowserState = _services.BrowserSession.Restore();
        if (_galleryBrowserState.SelectedSources.Count > 0)
            _browserNavigation.RestoreSelectedSources(_galleryBrowserState.SelectedSources);

        BuildSourceSelectors();
        _view.GalleryResultsList.AttachedToVisualTree += (_, _) =>
            Dispatcher.UIThread.Post(AttachGalleryResultsScrollViewer);
        _view.GalleryResultsList.SelectionChanged += async (_, _) =>
        {
            SyncGallerySelectionFromList();
            await ShowGalleryPostAsync();
        };
        _view.GalleryResultsList.DoubleTapped += async (_, _) => await OpenGalleryImageViewerAsync();
        _view.GallerySearchButton.Click += async (_, _) => await HandleGallerySearchActionAsync();
        _view.GalleryResetFiltersButton.Click += (_, _) => ResetGallerySearchFilters();
        _view.GalleryLoadingPauseButton.Click += (_, _) => ToggleGalleryLoadingPause();
        _view.GalleryLargeResultThumbnailsCheckBox.IsChecked = _galleryBrowserState.AllowLargeResultThumbnails;
        _view.GalleryBackgroundThumbnailsCheckBox.IsChecked = _galleryBrowserState.BackgroundThumbnailLoading;
        _view.GalleryThumbnailConcurrencySlider.Value = Math.Clamp(_galleryBrowserState.ThumbnailConcurrency, 1, 8);
        _view.GalleryThumbnailConcurrencyLabel.Text =
            $"{(int)_view.GalleryThumbnailConcurrencySlider.Value} workers";
        _view.GalleryLargeResultThumbnailsCheckBox.IsCheckedChanged += async (_, _) =>
        {
            SaveGalleryBrowserState();
            if (!_gallerySearchInProgress && _galleryPosts.Count > 0)
                await SearchGalleryAsync(true);
        };
        _view.GalleryBackgroundThumbnailsCheckBox.IsCheckedChanged += (_, _) =>
        {
            SaveGalleryBrowserState();
            if (_view.GalleryBackgroundThumbnailsCheckBox.IsChecked == true)
                _ = LoadNextGalleryThumbnailBatchAsync();
            else
                _view.GalleryStatusLabel.Text =
                    "Background thumbnail loading disabled · visible thumbnails remain enabled";
        };
        _view.GalleryThumbnailConcurrencySlider.ValueChanged += (_, e) =>
        {
            _view.GalleryThumbnailConcurrencyLabel.Text = $"{(int)Math.Round(e.NewValue)} workers";
            SaveGalleryBrowserState();
        };
        _view.GalleryAddTagButton.Click += (_, _) => AddGalleryTag(_view.GalleryTagInput.Text);
        _view.GalleryTagInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                AddGalleryTag(_view.GalleryTagInput.Text);
            }
        };
        _view.GalleryTagInput.TextChanged += async (_, _) => await RefreshGalleryTagSuggestionsAsync();
        // Selection can change when async suggestions are refreshed. Do not mutate
        // the input from SelectionChanged: only an explicit user action adds a tag.
        _view.GalleryTagSuggestions.PointerReleased += (_, e) =>
        {
            if (e.GetCurrentPoint(_view.GalleryTagSuggestions).Properties.PointerUpdateKind ==
                    PointerUpdateKind.LeftButtonReleased &&
                _view.GalleryTagSuggestions.SelectedItem is string tag)
                AddGalleryTag(tag);
        };
        _view.GalleryTagSuggestions.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _view.GalleryTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                AddGalleryTag(tag);
                _view.GalleryTagInput.Focus();
            }
        };
        _view.GalleryAddNegativeTagButton.Click += (_, _) => AddGalleryTag(_view.GalleryNegativeTagInput.Text, negative: true);
        _view.GalleryNegativeTagInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                AddGalleryTag(_view.GalleryNegativeTagInput.Text, negative: true);
            }
        };
        _view.GalleryNegativeTagInput.TextChanged += async (_, _) =>
            await RefreshGalleryTagSuggestionsAsync(negative: true);
        _view.GalleryNegativeTagSuggestions.PointerReleased += (_, e) =>
        {
            if (e.GetCurrentPoint(_view.GalleryNegativeTagSuggestions).Properties.PointerUpdateKind ==
                    PointerUpdateKind.LeftButtonReleased &&
                _view.GalleryNegativeTagSuggestions.SelectedItem is string tag)
                AddGalleryTag(tag, negative: true);
        };
        _view.GalleryNegativeTagSuggestions.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _view.GalleryNegativeTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                AddGalleryTag(tag, negative: true);
                _view.GalleryNegativeTagInput.Focus();
            }
        };
        _view.GalleryLocalTagInput.TextChanged += async (_, _) =>
            await RefreshGalleryLocalTagSuggestionsAsync();
        _view.GalleryAddLocalTagButton.Click += async (_, _) =>
            await AddLocalGalleryTagAsync(_view.GalleryLocalTagInput.Text);
        _view.GalleryLocalTagInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await AddLocalGalleryTagAsync(_view.GalleryLocalTagInput.Text);
            }
        };
        _view.GalleryLocalTagSuggestions.PointerReleased += async (_, e) =>
        {
            if (e.GetCurrentPoint(_view.GalleryLocalTagSuggestions).Properties.PointerUpdateKind ==
                    PointerUpdateKind.LeftButtonReleased &&
                _view.GalleryLocalTagSuggestions.SelectedItem is string tag)
                await AddLocalGalleryTagAsync(tag);
        };
        _view.GalleryLocalTagSuggestions.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _view.GalleryLocalTagSuggestions.SelectedItem is string tag)
            {
                e.Handled = true;
                await AddLocalGalleryTagAsync(tag);
                _view.GalleryLocalTagInput.Focus();
            }
        };
        _view.GallerySearchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await HandleGallerySearchActionAsync();
            }
        };
        _view.GalleryDestinationButton.Click += async (_, _) =>
        {
            await ChooseGalleryDestinationAsync();
            _view.PinterestBrowserDestinationLabel.Text = _galleryDestination ?? "No download folder selected";
            UpdateSiteBrowserDestinationLabels();
            await QueuePendingXMediaAsync();
            await QueuePendingPinterestMediaAsync();
            await QueuePendingSiteMediaAsync(_zerochanWebViewProvider, new SiteBrowserControls(_view.ZerochanBrowserAddressBox, _view.ZerochanBrowserOpenButton, _view.ZerochanBrowserCaptureButton, _view.ZerochanBrowserDestinationButton, _view.ZerochanBrowserStatusLabel, _view.ZerochanBrowserStartButton, _view.ZerochanBrowserStopButton, _view.ZerochanBrowserDestinationLabel, _view.ZerochanCaptureStatsLabel, _view.ZerochanScrollSpeedSlider, _view.ZerochanScrollSpeedLabel, _view.ZerochanBrowserWebView));
            await QueuePendingSiteMediaAsync(_rule34WebViewProvider, new SiteBrowserControls(_view.Rule34BrowserAddressBox, _view.Rule34BrowserOpenButton, _view.Rule34BrowserCaptureButton, _view.Rule34BrowserDestinationButton, _view.Rule34BrowserStatusLabel, _view.Rule34BrowserStartButton, _view.Rule34BrowserStopButton, _view.Rule34BrowserDestinationLabel, _view.Rule34CaptureStatsLabel, _view.Rule34ScrollSpeedSlider, _view.Rule34ScrollSpeedLabel, _view.Rule34BrowserWebView));
        };
        _view.SettingsButton.Click += async (_, _) => await ShowGallerySettingsAsync();
        _view.SettingsButton2.Click += async (_, _) => await ShowGallerySettingsAsync();
        _view.GalleryDownloadCurrentButton.Click += async (_, _) => await EnqueueSelectedGalleryPostAsync();
        _view.GalleryDownloadAllButton.Click += async (_, _) => await EnqueueGalleryResultsAsync();
        _view.GalleryDownloadAllPagesButton.Click += async (_, _) => await ToggleDownloadAllAsync();
        _view.GallerySequentialButton.Click += async (_, _) => await StartSequentialGalleryLoadingAsync();
        _view.GallerySequentialStopButton.Click += async (_, _) => await StopSequentialGalleryLoadingFromPanelAsync();
        _view.GalleryDownloadAllStopButton.Click += (_, _) => StopDownloadAll();
        _view.GalleryQueuePauseButton.Click += (_, _) => PauseGalleryDownloads();
        _view.GalleryQueueResumeButton.Click += async (_, _) => await ResumeGalleryDownloadsAsync();
        _view.GalleryQueueOrderComboBox.SelectionChanged += async (_, _) => await ChangeGalleryQueueOrderAsync();
        _view.GalleryQueueRetryButton.Click += async (_, _) => await RetryFailedGalleryDownloadsAsync();
        _view.GalleryQueueRemoveSelectedButton.Click += async (_, _) => await RemoveSelectedGalleryQueueItemsAsync();
        _view.GalleryQueueClearCompletedButton.Click += async (_, _) => await ClearCompletedGalleryQueueItemsAsync();
        _view.GalleryQueueClearAllButton.Click += async (_, _) => await ClearAllGalleryQueueItemsAsync();

        _galleryQueueInitialization = LoadGalleryQueueAsync();

        LoadDownloadAllSettings();

        // Pause is a runtime control, not a durable session state. The browser session
        // is restored automatically below, so restoring a persisted paused gate here
        // would block its very first provider request until the user manually resumes.
        _galleryLoadingPauseGate.Resume();
        _galleryBrowserState.IsPaused = false;

        UpdateGalleryLoadingPauseButton();
        _ = RestoreGalleryBrowserSessionAsync();
        _view.XBrowserDestinationLabel.Text = string.IsNullOrWhiteSpace(_galleryDestination)
            ? "No download folder selected"
            : _galleryDestination;
        _view.PinterestBrowserDestinationLabel.Text = _view.XBrowserDestinationLabel.Text;
        _ = EnsureLocalGalleryFileIndexAsync();

        ConfigureXBrowser();
        ConfigurePinterestBrowser();
        ConfigureSiteBrowsers();
    }

    private void BuildSourceSelectors()
    {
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
                IsChecked = _browserNavigation.IsSourceSelected(option.Id),
                Margin = new Thickness(5, 1),
                FontSize = 11
            };
            sourceCheckBox.IsCheckedChanged += async (_, _) =>
            {
                var selectionChanged = _browserNavigation.SetSourceSelected(
                    option.Id, sourceCheckBox.IsChecked == true);
                if (!selectionChanged)
                    return;
                _view.GalleryFooterLabel.Text = _browserNavigation.SelectedSourceIds.Count == 0
                    ? "Select at least one gallery source"
                    : $"Selected sources: {string.Join(", ", GetSelectedGalleryProviders().Select(x => x.DisplayName))}";
                if (_galleryPosts.Count > 0 && _browserNavigation.SelectedSourceIds.Count > 0)
                    await SearchGalleryAsync(true);
            };
            _view.GallerySourceSelectors.Children.Add(sourceCheckBox);
        }
    }

    private IReadOnlyList<IGallerySourceProvider> GetSelectedGalleryProviders() =>
        _galleryProviders.Providers
            .Where(provider => _browserNavigation.IsSourceSelected(provider.SourceId))
            .OrderBy(provider => provider.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private IGallerySourceProvider GetSelectedGalleryProvider() =>
        GetSelectedGalleryProviders().FirstOrDefault()
        ?? throw new InvalidOperationException("Select at least one gallery source.");

    private string BuildGalleryQuery() => _criteria.BuildQuery();

    public void SaveBrowserState() => SaveGalleryBrowserState();

    public void Dispose()
    {
        // The ScrollViewer can outlive this presenter while the view is being torn down.
        // Detach the event so it cannot retain or call a disposed controller.
        if (_galleryResultsScrollViewer is not null)
        {
            _galleryResultsScrollViewer.ScrollChanged -= OnGalleryResultsScrollChanged;
            _galleryResultsScrollViewer = null;
        }

        // Stop the viewer before disposing the provider instances it may still be cancelling/awaiting.
        _sequentialGalleryViewer?.Close();
        _galleryPreviewCancellation?.Cancel();
        _galleryPreviewCancellation?.Dispose();
        _galleryThumbnailsCancellation?.Cancel();
        _galleryThumbnailsCancellation?.Dispose();
        _galleryThumbnailBitmapCache.Clear();
        foreach (var item in _galleryDiscoveredPosts)
        {
            item.PropertyChanged -= OnGalleryPostPreviewPropertyChanged;
            item.Dispose();
        }
        _galleryDiscoveredPosts.Clear();
        _galleryPreviewBitmap?.Dispose();
        _galleryDownloadCancellation?.Cancel();
        _galleryDownloadCancellation?.Dispose();
        _downloadAllRun?.Cancel();
        _downloadAllCancellation?.Cancel();
        _downloadAllCancellation?.Dispose();
        _galleryThumbnailCache.Clear();
        _galleryTagSuggestionCancellation?.Cancel();
        _galleryTagSuggestionCancellation?.Dispose();
        _galleryNegativeTagSuggestionCancellation?.Cancel();
        _galleryNegativeTagSuggestionCancellation?.Dispose();
        _galleryLocalTagsCancellation?.Cancel();
        _galleryLocalTagsCancellation?.Dispose();
        _galleryLocalTagSuggestionsCancellation?.Cancel();
        _galleryLocalTagSuggestionsCancellation?.Dispose();
        foreach (var gate in _siteBrowserBatchGates.Values)
            gate.Dispose();
        _siteBrowserBatchGates.Clear();
    }
}
