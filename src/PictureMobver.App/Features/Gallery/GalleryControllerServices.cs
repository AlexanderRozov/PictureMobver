using Microsoft.Extensions.Logging;
using PictureMobver.App;
using PictureMobver.App.Configuration;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Imaging;

namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Feature-scoped dependencies required by the Gallery presenter. The desktop composition root
/// creates this object; the presenter never receives or navigates the global composition root.
/// </summary>
internal sealed record GalleryControllerServices(
    GalleryBrowserSessionCoordinator BrowserSession,
    GalleryBrowserNavigationState BrowserNavigation,
    AsyncPauseGate LoadingPauseGate,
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
    Func<ViewerMediaDiskCache> CreateViewerMediaCache,
    ILogger<GalleryImageViewerWindow> ViewerLogger,
    SkiaImageConverter ImageConverter);
