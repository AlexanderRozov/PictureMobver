
namespace PictureMobver.App.Features.Gallery;

internal sealed partial class GalleryController
{
    private readonly List<WebCaptureBrowserController> _webCaptureBrowsers = [];

    private void ConfigureWebCaptureBrowsers()
    {
        _webCaptureBrowsers.Add(new WebCaptureBrowserController(
            WebCaptureProfiles.X,
            new WebCaptureBrowserControls(
                _view.XBrowserAddressBox, _view.XBrowserOpenButton, _view.XBrowserCaptureButton,
                _view.XBrowserDestinationButton, _view.XBrowserStatusLabel, _view.XBrowserStartButton,
                _view.XBrowserStopButton, _view.XBrowserDestinationLabel, _view.XCaptureStatsLabel,
                _view.XScrollSpeedSlider, _view.XScrollSpeedLabel, _view.XBrowserWebView),
            _services.XCaptureProvider,
            _galleryQueueViewModel,
            () => _galleryDestination,
            ChooseGalleryDestinationAsync,
            UpdateWebCaptureDestinationLabels,
            () => _queuePresenter.Initialization,
            () => _view.XIncludeQuotedCheckBox.IsChecked == true));

        _webCaptureBrowsers.Add(new WebCaptureBrowserController(
            WebCaptureProfiles.Pinterest,
            new WebCaptureBrowserControls(
                _view.PinterestBrowserAddressBox, _view.PinterestBrowserOpenButton,
                _view.PinterestBrowserCaptureButton, _view.PinterestBrowserDestinationButton,
                _view.PinterestBrowserStatusLabel, _view.PinterestBrowserStartButton,
                _view.PinterestBrowserStopButton, _view.PinterestBrowserDestinationLabel,
                _view.PinterestCaptureStatsLabel, _view.PinterestScrollSpeedSlider,
                _view.PinterestScrollSpeedLabel, _view.PinterestBrowserWebView),
            _services.PinterestCaptureProvider,
            _galleryQueueViewModel,
            () => _galleryDestination,
            ChooseGalleryDestinationAsync,
            UpdateWebCaptureDestinationLabels,
            () => _queuePresenter.Initialization));

        _webCaptureBrowsers.Add(CreateSiteWebCaptureBrowser(
            WebCaptureProfiles.Zerochan,
            _services.ZerochanCaptureProvider,
            new WebCaptureBrowserControls(
                _view.ZerochanBrowserAddressBox, _view.ZerochanBrowserOpenButton,
                _view.ZerochanBrowserCaptureButton, _view.ZerochanBrowserDestinationButton,
                _view.ZerochanBrowserStatusLabel, _view.ZerochanBrowserStartButton,
                _view.ZerochanBrowserStopButton, _view.ZerochanBrowserDestinationLabel,
                _view.ZerochanCaptureStatsLabel, _view.ZerochanScrollSpeedSlider,
                _view.ZerochanScrollSpeedLabel, _view.ZerochanBrowserWebView)));

        _webCaptureBrowsers.Add(CreateSiteWebCaptureBrowser(
            WebCaptureProfiles.Rule34,
            _services.Rule34CaptureProvider,
            new WebCaptureBrowserControls(
                _view.Rule34BrowserAddressBox, _view.Rule34BrowserOpenButton,
                _view.Rule34BrowserCaptureButton, _view.Rule34BrowserDestinationButton,
                _view.Rule34BrowserStatusLabel, _view.Rule34BrowserStartButton,
                _view.Rule34BrowserStopButton, _view.Rule34BrowserDestinationLabel,
                _view.Rule34CaptureStatsLabel, _view.Rule34ScrollSpeedSlider,
                _view.Rule34ScrollSpeedLabel, _view.Rule34BrowserWebView)));
    }

    private WebCaptureBrowserController CreateSiteWebCaptureBrowser(
        WebCaptureBrowserProfile profile,
        WebCaptureProviderBridge provider,
        WebCaptureBrowserControls controls) =>
        new(
            profile,
            controls,
            provider,
            _galleryQueueViewModel,
            () => _galleryDestination,
            ChooseGalleryDestinationAsync,
            UpdateWebCaptureDestinationLabels,
            () => _queuePresenter.Initialization);

    private void UpdateWebCaptureDestinationLabels()
    {
        foreach (var browser in _webCaptureBrowsers)
            browser.UpdateDestinationLabel();
    }
}
