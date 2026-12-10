using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PictureMobver.App.Composition;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Gallery;
using PictureMobver.App.Features.LocalLibrary;
using PictureMobver.App.Features.Shell;
using PictureMobver.Infrastructure.Gallery;
using PictureMobver.Infrastructure.Sources.XProvider;

namespace PictureMobver.App;

/// <summary>
/// Desktop window shell. It owns composition, control lookup, lifecycle and the tray/close
/// contract only; every gallery, local-library and browser-capture workflow lives in a presenter.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly DesktopComposition _composition;
    private readonly XWebViewGalleryProvider _xProvider;
    private readonly GalleryController _galleryController;
    private readonly LocalLibraryController _localLibraryController;
    private readonly ShellController _shellController;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();

        _xProvider = new XWebViewGalleryProvider();
        _composition = DesktopComposition.Create(_xProvider);

        var galleryView = new GalleryView(
            MainTabs,
            GalleryStatusLabel,
            GallerySearchProgressBar,
            GallerySourceSelectors,
            GalleryDestinationButton,
            SettingsButton,
            SettingsButton2,
            GalleryLoadingPauseButton,
            GalleryTagInput,
            GalleryAddTagButton,
            GalleryTagSuggestions,
            GalleryNegativeTagInput,
            GalleryAddNegativeTagButton,
            GalleryNegativeTagSuggestions,
            GallerySelectedTags,
            GalleryNegativeSelectedTags,
            GallerySearchBox,
            GallerySearchButton,
            GalleryResetFiltersButton,
            GalleryMetadataLabel,
            GallerySourceStatsPanel,
            GalleryPageSizeSlider,
            GalleryLargeResultThumbnailsCheckBox,
            GalleryBackgroundThumbnailsCheckBox,
            GalleryThumbnailConcurrencySlider,
            GalleryThumbnailConcurrencyLabel,
            GalleryThumbnailStatsLabel,
            GalleryPageLabel,
            GalleryResultsList,
            GalleryPreviewImage,
            GallerySelectedPostLabel,
            GalleryPreviewDetailsLabel,
            GalleryPreviewTagsPanel,
            GalleryLocalTagsPanel,
            GalleryLocalTagInput,
            GalleryAddLocalTagButton,
            GalleryLocalTagSuggestions,
            GalleryPreviewErrorLabel,
            GalleryDownloadStartPageInput,
            GalleryDownloadImageLimitInput,
            GalleryDownloadPageLimitInput,
            GalleryDownloadCurrentButton,
            GalleryDownloadAllButton,
            GalleryDownloadAllPagesButton,
            GalleryDownloadAllStopButton,
            GalleryDownloadLanesLabel,
            GalleryDownloadLanesSlider,
            GallerySequentialFormatComboBox,
            GallerySequentialButton,
            GallerySequentialStopButton,
            GalleryDownloadAllProgressLabel,
            GalleryDownloadAllProgressBar,
            GalleryDownloadLanesList,
            GalleryInlineQueueSummaryLabel,
            GalleryFooterLabel,
            UiScaleGallerySlider,
            UiScaleDownloadsSlider,
            GalleryQueueSummaryLabel,
            GalleryQueuePauseButton,
            GalleryQueueResumeButton,
            GalleryQueueRetryButton,
            GalleryQueueRemoveSelectedButton,
            GalleryQueueClearCompletedButton,
            GalleryQueueClearAllButton,
            GalleryQueueOrderComboBox,
            GalleryQueueCurrentLabel,
            GalleryQueueSpeedLabel,
            GalleryQueueProgressBar,
            GalleryQueueProgressDetailLabel,
            GalleryQueueList,
            GalleryQueueFooterLabel,
            XBrowserAddressBox,
            XBrowserOpenButton,
            XBrowserCaptureButton,
            XBrowserDestinationButton,
            XBrowserStatusLabel,
            XBrowserStartButton,
            XBrowserStopButton,
            XIncludeQuotedCheckBox,
            XScrollSpeedSlider,
            XScrollSpeedLabel,
            XBrowserDestinationLabel,
            XCaptureStatsLabel,
            XBrowserWebView,
            PinterestBrowserAddressBox,
            PinterestBrowserOpenButton,
            PinterestBrowserCaptureButton,
            PinterestBrowserDestinationButton,
            PinterestBrowserStatusLabel,
            PinterestBrowserStartButton,
            PinterestBrowserStopButton,
            PinterestBrowserDestinationLabel,
            PinterestCaptureStatsLabel,
            PinterestScrollSpeedSlider,
            PinterestScrollSpeedLabel,
            PinterestBrowserWebView,
            ZerochanBrowserAddressBox,
            ZerochanBrowserOpenButton,
            ZerochanBrowserCaptureButton,
            ZerochanBrowserDestinationButton,
            ZerochanBrowserStatusLabel,
            ZerochanBrowserStartButton,
            ZerochanBrowserStopButton,
            ZerochanBrowserDestinationLabel,
            ZerochanCaptureStatsLabel,
            ZerochanScrollSpeedSlider,
            ZerochanScrollSpeedLabel,
            ZerochanBrowserWebView,
            Rule34BrowserAddressBox,
            Rule34BrowserOpenButton,
            Rule34BrowserCaptureButton,
            Rule34BrowserDestinationButton,
            Rule34BrowserStatusLabel,
            Rule34BrowserStartButton,
            Rule34BrowserStopButton,
            Rule34BrowserDestinationLabel,
            Rule34CaptureStatsLabel,
            Rule34ScrollSpeedSlider,
            Rule34ScrollSpeedLabel,
            Rule34BrowserWebView);

        var localLibraryView = new LocalLibraryView(
            ImageList,
            PreviewImage,
            ProviderTagsPanel,
            LocalTagsPanel,
            LocalTagInput,
            AddLocalTagButton,
            LocalTagSuggestions,
            IncludeTagInput,
            AddIncludeTagButton,
            IncludeTagSuggestions,
            IncludedTagChips,
            ExcludeTagInput,
            AddExcludeTagButton,
            ExcludeTagSuggestions,
            ExcludedTagChips,
            SourceLabel,
            QueueLabel,
            StatusLabel,
            FileInfoLabel,
            OpenSourceButton,
            RescanButton,
            PreviousButton,
            SkipButton,
            UndoButton,
            RetouchButton,
            RetouchSelectedButton,
            AddDestinationButton,
            DuplicateFinderButton,
            DestinationButtons,
            ModeComboBox,
            SearchBox,
            UiScaleLocalSlider);

        var shellView = new ShellView(
            MainTabsScaleHost,
            UiScaleLocalSlider,
            UiScaleGallerySlider,
            UiScaleDownloadsSlider,
            SearchBox,
            ModeComboBox,
            GalleryTagInput,
            GalleryNegativeTagInput,
            GalleryTagSuggestions,
            GalleryNegativeTagSuggestions,
            GallerySearchBox,
            GalleryDownloadStartPageInput,
            GalleryDownloadImageLimitInput,
            GalleryDownloadPageLimitInput,
            XBrowserAddressBox);

        _localLibraryController = new LocalLibraryController(
            localLibraryView,
            this,
            PickFolderAsync,
            _composition.Catalog,
            _composition.PreviewProvider,
            _composition.FileSortService,
            _composition.DuplicateRepository,
            _composition.DuplicateScanner,
            _composition.MediaAssetRegistrar,
            _composition.MediaLibraryRepository,
            _composition.TagRepository,
            _composition.AssignTags,
            _composition.RemoveTags,
            _composition.SearchTags,
            _composition.GetOrCreateTag);
        var galleryBrowserSessionStore = new JsonGalleryBrowserSessionStore();
        _galleryController = new GalleryController(
            galleryView,
            this,
            PickFolderAsync,
            _composition.CreateGalleryControllerServices(galleryBrowserSessionStore),
            _xProvider,
            _composition.PinterestWebViewProvider,
            _composition.ZerochanWebViewProvider,
            _composition.Rule34WebViewProvider);
        _shellController = new ShellController(shellView, _localLibraryController);

        _localLibraryController.Attach();
        _galleryController.Attach();
        _shellController.Attach(this);

        Closing += (_, e) =>
        {
            _galleryController.SaveBrowserState();
            if (_allowClose)
                return;
            e.Cancel = true;
            Hide();
        };
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.FirstOrDefault()?.Path.LocalPath;
    }

    // XAML compilation binds the template button to this name. The handler is only a
    // forwarder: duplicate-review rules stay in the local-library presenter.
    private async void ReviewDuplicateGroup_Click(object? sender, RoutedEventArgs e) =>
        await _localLibraryController.ReviewDuplicateGroupAsync(sender, e);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty && WindowState == WindowState.Minimized)
            Hide();
    }

    public void CloseApplication()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _galleryController.Dispose();
        _localLibraryController.Dispose();
        _shellController.Dispose();
        _composition.Dispose();
        _xProvider.Dispose();
        base.OnClosed(e);
    }
}
