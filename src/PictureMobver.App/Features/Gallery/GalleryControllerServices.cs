using Microsoft.Extensions.Logging;
using PictureMobver.App.Configuration;
using PictureMobver.App.Gallery;
using PictureMobver.Application.Caching;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Imaging;
using PictureMobver.Application.Sources;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Feature-scoped dependencies required by the Gallery presenter. The desktop composition root
/// creates this object; the presenter never receives or navigates the global composition root.
/// </summary>
internal sealed record GalleryControllerServices(
    GalleryBrowserSessionCoordinator BrowserSession,
    GalleryBrowserNavigationState BrowserNavigation,
    GallerySearchSessionCoordinator SearchSession,
    GallerySearchProgressTracker SearchProgress,
    GalleryThumbnailPipelineState ThumbnailPipeline,
    GalleryProviderSettingsStore ProviderSettingsStore,
    GallerySourceProviderRegistry Providers,
    ILocalGalleryFileIndexFactory LocalGalleryFileIndexFactory,
    IGalleryDownloadQueue DownloadQueue,
    IGalleryDownloadOutcomeRecorder OutcomeRecorder,
    IMediaFileStore MediaFileStore,
    GallerySearchService SearchService,
    SearchGalleryPageUseCase SearchGalleryPage,
    GalleryLocalTagService LocalTags,
    GalleryThumbnailCoordinator ThumbnailCoordinator,
    GalleryThumbnailAcquisitionService ThumbnailAcquisition,
    IDownloadAllSettingsStore DownloadAllSettingsStore,
    DownloadAllCoordinator DownloadAllCoordinator,
    Action<string?, string?> ConfigureRule34Credentials,
    Action<string?> ConfigurePixivSession,
    Action<string?> ConfigurePinterestAccessToken,
    Action<string?> ConfigureZerochanUserName,
    Func<IViewerMediaCache> CreateViewerMediaCache,
    ILogger<GalleryImageViewerWindow> ViewerLogger,
    IImageConverter ImageConverter,
    IAnimatedImageDecoder AnimationDecoder,
    IImageFilePreviewDecoder ImageFilePreviewDecoder,
    IWeightedCache<string, byte[]> ThumbnailByteCache,
    IGalleryThumbnailRenderer ThumbnailRenderer,
    WebCaptureProviderBridge XCaptureProvider,
    WebCaptureProviderBridge PinterestCaptureProvider,
    WebCaptureProviderBridge ZerochanCaptureProvider,
    WebCaptureProviderBridge Rule34CaptureProvider,
    AppThemeSettingsStore ThemeSettingsStore);
