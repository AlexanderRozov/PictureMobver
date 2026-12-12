using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Gallery;
using PictureMobver.App.Features.LocalLibrary;
using PictureMobver.App.Gallery;
using PictureMobver.Application.Caching;
using PictureMobver.Application.CharacterStudio;
using PictureMobver.Application.Catalog;
using PictureMobver.Application.Compression;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Imaging;
using PictureMobver.Application.Sources;
using PictureMobver.Application.Tags;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Duplicates;
using PictureMobver.Core.Media;
using PictureMobver.Core.Retouch.Abstractions;
using PictureMobver.Core.Tags;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.CharacterStudio;
using PictureMobver.Infrastructure.Compression;
using PictureMobver.Infrastructure.Diagnostics;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Duplicates;
using PictureMobver.Infrastructure.Files;
using PictureMobver.Infrastructure.Gallery;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Media;
using PictureMobver.Infrastructure.Retouch;
using PictureMobver.Infrastructure.Serialization;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.Infrastructure.Sources.Danboru;
using PictureMobver.Infrastructure.Sources.E621;
using PictureMobver.Infrastructure.Sources.EHentai;
using PictureMobver.Infrastructure.Sources.Gelboru;
using PictureMobver.Infrastructure.Sources.Konchan;
using PictureMobver.Infrastructure.Sources.Pinterest;
using PictureMobver.Infrastructure.Sources.Pixiv;
using PictureMobver.Infrastructure.Sources.Rule34;
using PictureMobver.Infrastructure.Sources.Safeboru;
using PictureMobver.Infrastructure.Sources.SiteWebView;
using PictureMobver.Infrastructure.Sources.WallHeaven;
using PictureMobver.Infrastructure.Sources.XProvider;
using PictureMobver.Infrastructure.Sources.Yandere;
using PictureMobver.Infrastructure.Sources.Zerochan;
using PictureMobver.Infrastructure.Tags;

namespace PictureMobver.App.Composition;

/// <summary>
/// Desktop composition root. All registrations are explicit so the graph remains
/// predictable for trimming and Native AOT. Feature controllers receive narrow dependencies.
/// </summary>
public sealed class DesktopComposition : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IDisposable[] _ownedProviders;
    private bool _disposed;

    private DesktopComposition(ServiceProvider services, IDisposable[] ownedProviders)
    {
        _services = services;
        _ownedProviders = ownedProviders;
    }

    public static DesktopComposition Create(
        XWebViewGalleryProvider? xProvider = null,
        GalleryProviderSettingsStore? providerSettingsStore = null)
    {
        xProvider ??= new XWebViewGalleryProvider();
        providerSettingsStore ??= new GalleryProviderSettingsStore(
            new JsonFileStore<StoredSettings>(GalleryProviderSettingsStore.SettingsPath, AppJsonContext.Default.StoredSettings));
        var themeSettingsStore = new AppThemeSettingsStore(
            new JsonFileStore<AppThemeSettings>(AppThemeSettingsStore.SettingsPath, AppJsonContext.Default.AppThemeSettings));
        var comfyUiSettingsStore = new ComfyUiSettingsStore(
            new JsonFileStore<ComfyUiSettings>(ComfyUiSettingsStore.SettingsPath, AppJsonContext.Default.ComfyUiSettings));
        var comfyUiSettings = comfyUiSettingsStore.Load();
        var comfyUiHttpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var providerSettings = providerSettingsStore.Load();

        var danbooru = new DanbooruGalleryProvider();
        var gelbooru = new GelbooruGalleryProvider();
        var safebooru = new SafebooruGalleryProvider();
        var konachan = new KonachanGalleryProvider();
        var e621 = new E621GalleryProvider();
        var yandere = new YandereGalleryProvider();
        var rule34 = new Rule34GalleryProvider();
        var ehentai = new EHentaiGalleryProvider();
        var wallhaven = new WallhavenGalleryProvider();
        var pixiv = new PixivGalleryProvider(sessionId: providerSettings.PixivSessionId);
        var pinterest = new PinterestGalleryProvider(accessToken: providerSettings.PinterestAccessToken);
        var pinterestWebView = new PinterestWebViewGalleryProvider();
        var zerochan = new ZerochanGalleryProvider(userName: providerSettings.ZerochanUserName);
        var zerochanWebView = new SiteWebViewGalleryProvider(SiteWebViewProfile.Zerochan);
        var rule34WebView = new SiteWebViewGalleryProvider(SiteWebViewProfile.Rule34);

        IGallerySourceProvider[] providers =
        [
            danbooru,
            gelbooru,
            safebooru,
            konachan,
            e621,
            yandere,
            rule34,
            ehentai,
            xProvider,
            wallhaven,
            pixiv,
            pinterest,
            pinterestWebView,
            zerochan,
            zerochanWebView,
            rule34WebView
        ];

        var registry = new GallerySourceProviderRegistry(providers);
        var sourceProvider = new LocalFolderImageSourceProvider();
        var imageProviders = new ImageSourceProviderRegistry([sourceProvider]);
        var catalog = new StreamImageCatalog(imageProviders);
        IImagePreviewProvider previewProvider = new CachedImagePreviewProvider(
            new SkiaImagePreviewProvider(sourceProvider, maxConcurrentDecodes: 2));
        var outcomeJournal = new GalleryDownloadOutcomeJournal();
        var queue = new GalleryDownloadQueue(outcomeRecorder: outcomeJournal);
        var failureLog = new DownloadAllFailureLog();
        var postDownloader = new GalleryPostDownloadService();
        var downloadAllCoordinator = new DownloadAllCoordinator(registry, postDownloader, outcomeJournal, failureLog);
        IDownloadAllSettingsStore downloadAllSettingsStore = new JsonDownloadAllSettingsStore();
        ILocalGalleryFileIndexFactory localGalleryFileIndexFactory = new LocalGalleryFileIndexFactory();
        var galleryThumbnailCoordinator = new GalleryThumbnailCoordinator();
        var duplicateRepository = new SqliteDuplicateIndexRepository();
        var mediaLibraryRepository = new SqliteMediaLibraryRepository();
        IMediaAssetRegistrar mediaAssetRegistrar = new MediaAssetRegistrar(mediaLibraryRepository);
        var tagRepository = new SqliteTagRepository();
        var mediaSearchRepository = new SqliteMediaSearchRepository();
        var duplicateScanner = new DuplicateScanner(repository: duplicateRepository);
        IInpaintingEngine inpaintingEngine = new OpenCvInpaintingEngine();
        IMediaFileStore mediaFileStore = new AtomicMediaFileStore();
        var searchGalleryPage = new SearchGalleryPageUseCase(registry);
        var gallerySearch = new GallerySearchService(searchGalleryPage);
        var galleryTags = new GalleryLocalTagService(mediaLibraryRepository, mediaAssetRegistrar, tagRepository);
        var thumbnailAcquisition = new GalleryThumbnailAcquisitionService(registry, queue);
        var imageConverter = new SkiaImageConverter();
        IImageCompressor imageCompressor = new SkiaImageCompressor();
        IAnimatedImageDecoder animationDecoder = new SkiaAnimatedImageDecoderAdapter();
        IImageFilePreviewDecoder imageFilePreviewDecoder = new SkiaImageFilePreviewDecoder();
        IWeightedCache<string, byte[]> thumbnailByteCache = new WeightedLruCache<string, byte[]>(64L * 1024 * 1024);
        IGalleryThumbnailRenderer thumbnailRenderer = new SkiaGalleryThumbnailRendererAdapter();

        var services = new ServiceCollection();
        services.AddSingleton(registry);
        services.AddSingleton<Rule34GalleryProvider>(rule34);
        services.AddSingleton<PixivGalleryProvider>(pixiv);
        services.AddSingleton<PinterestGalleryProvider>(pinterest);
        services.AddSingleton<PinterestWebViewGalleryProvider>(pinterestWebView);
        services.AddSingleton<ZerochanGalleryProvider>(zerochan);
        services.AddSingleton<XWebViewGalleryProvider>(xProvider);

        services.AddKeyedSingleton<SiteWebViewGalleryProvider>("zerochan", zerochanWebView);
        services.AddKeyedSingleton<SiteWebViewGalleryProvider>("rule34", rule34WebView);

        services.AddSingleton(providerSettingsStore);
        services.AddSingleton(themeSettingsStore);
        services.AddSingleton(comfyUiSettingsStore);
        var characterProjectStore = new CharacterProjectStore(
            CharacterProjectStore.DefaultProjectsRoot,
            imageFilePreviewDecoder);
        services.AddSingleton<ICharacterProjectStore>(characterProjectStore);
        services.AddSingleton(new CharacterProjectService(characterProjectStore));
        services.AddSingleton(comfyUiHttpClient);
        services.AddSingleton<ICharacterAiBackend>(
            new ComfyUiClient(comfyUiHttpClient, new Uri(comfyUiSettings.BaseUrl)));
        services.AddSingleton<IFileSortService>(new FileSortService());
        services.AddSingleton(sourceProvider);
        services.AddSingleton(catalog);
        services.AddSingleton(previewProvider);
        services.AddSingleton(duplicateRepository);
        services.AddSingleton(mediaSearchRepository);
        services.AddSingleton(postDownloader);
        services.AddSingleton(downloadAllCoordinator);
        services.AddSingleton(downloadAllSettingsStore);
        services.AddSingleton(localGalleryFileIndexFactory);
        services.AddSingleton(galleryThumbnailCoordinator);
        services.AddSingleton(searchGalleryPage);
        services.AddSingleton(gallerySearch);
        services.AddSingleton(galleryTags);
        services.AddSingleton(thumbnailAcquisition);
        services.AddSingleton(imageConverter);
        services.AddSingleton(imageCompressor);
        services.AddSingleton(thumbnailByteCache);
        
        services.AddSingleton<IDuplicateIndexRepository>(duplicateRepository);
        services.AddSingleton<IMediaLibraryRepository>(mediaLibraryRepository);
        services.AddSingleton<IMediaAssetRegistrar>(mediaAssetRegistrar);
        services.AddSingleton<ITagRepository>(tagRepository);
        services.AddSingleton<IMediaFileStore>(mediaFileStore);
        services.AddSingleton<IDuplicateScanner>(duplicateScanner);
        services.AddSingleton<IInpaintingEngine>(inpaintingEngine);
        services.AddSingleton<IImageConverter>(imageConverter);
        services.AddSingleton<IAnimatedImageDecoder>(animationDecoder);
        services.AddSingleton<IImageFilePreviewDecoder>(imageFilePreviewDecoder);
        services.AddSingleton<IImageCompressor>(imageCompressor);
        services.AddSingleton<IWeightedCache<string, byte[]>>(thumbnailByteCache);
        services.AddSingleton<IGalleryThumbnailRenderer>(thumbnailRenderer);
        services.AddSingleton<IGalleryDownloadQueue>(queue);
        services.AddSingleton<IGalleryDownloadOutcomeRecorder>(outcomeJournal);

        services.AddSingleton(new AssignTagsUseCase(tagRepository));
        services.AddSingleton(new RemoveTagsUseCase(tagRepository));
        services.AddSingleton(new GetOrCreateTagUseCase(tagRepository));

        var serviceProvider = services.BuildServiceProvider();
        IDisposable[] ownedProviders =
        [
            danbooru, gelbooru, safebooru, konachan, e621, yandere, rule34, ehentai,
            wallhaven, pixiv, pinterest, pinterestWebView, zerochan, zerochanWebView, rule34WebView, xProvider
        ];

        return new DesktopComposition(serviceProvider, ownedProviders);
    }

    public IImageCompressor ImageCompressor => _services.GetRequiredService<IImageCompressor>();
    public AppThemeSettingsStore ThemeSettingsStore => _services.GetRequiredService<AppThemeSettingsStore>();
    public ComfyUiSettingsStore ComfyUiSettingsStore => _services.GetRequiredService<ComfyUiSettingsStore>();
    public CharacterProjectService CharacterProjectService => _services.GetRequiredService<CharacterProjectService>();
    public ICharacterAiBackend CharacterAiBackend => _services.GetRequiredService<ICharacterAiBackend>();

    internal LocalLibraryController CreateLocalLibraryController(
        LocalLibraryView view,
        Window owner,
        Func<string, Task<string?>> pickFolder) =>
        new(
            view,
            owner,
            pickFolder,
            _services.GetRequiredService<StreamImageCatalog>(),
            _services.GetRequiredService<IImagePreviewProvider>(),
            _services.GetRequiredService<IFileSortService>(),
            _services.GetRequiredService<IDuplicateIndexRepository>(),
            _services.GetRequiredService<IDuplicateScanner>(),
            _services.GetRequiredService<IMediaAssetRegistrar>(),
            _services.GetRequiredService<IMediaLibraryRepository>(),
            _services.GetRequiredService<ITagRepository>(),
            _services.GetRequiredService<AssignTagsUseCase>(),
            _services.GetRequiredService<RemoveTagsUseCase>(),
            _services.GetRequiredService<GetOrCreateTagUseCase>(),
            _services.GetRequiredService<IInpaintingEngine>());

    internal GalleryController CreateGalleryController(
        GalleryView view,
        Window owner,
        Func<string, Task<string?>> pickFolder,
        IGalleryBrowserSessionStore browserStore) =>
        new(
            view,
            owner,
            pickFolder,
            CreateGalleryControllerServices(browserStore));

    private IViewerMediaCache CreateViewerMediaCache(long capacityBytes = 768L * 1024 * 1024) =>
        new ViewerMediaDiskCache(_services.GetRequiredService<IMediaFileStore>(), capacityBytes);

    private ILogger<T> CreateLogger<T>() => PictureMobverLogging.CreateLogger<T>();

    private GalleryControllerServices CreateGalleryControllerServices(IGalleryBrowserSessionStore browserStore) => new(
        new GalleryBrowserSessionCoordinator(browserStore),
        new GalleryBrowserNavigationState(),
        new GallerySearchSessionCoordinator(),
        new GallerySearchProgressTracker(),
        new GalleryThumbnailPipelineState(),
        _services.GetRequiredService<GalleryProviderSettingsStore>(),
        _services.GetRequiredService<GallerySourceProviderRegistry>(),
        _services.GetRequiredService<ILocalGalleryFileIndexFactory>(),
        _services.GetRequiredService<IGalleryDownloadQueue>(),
        _services.GetRequiredService<IGalleryDownloadOutcomeRecorder>(),
        _services.GetRequiredService<IMediaFileStore>(),
        _services.GetRequiredService<GallerySearchService>(),
        _services.GetRequiredService<SearchGalleryPageUseCase>(),
        _services.GetRequiredService<GalleryLocalTagService>(),
        _services.GetRequiredService<GalleryThumbnailCoordinator>(),
        _services.GetRequiredService<GalleryThumbnailAcquisitionService>(),
        _services.GetRequiredService<IDownloadAllSettingsStore>(),
        _services.GetRequiredService<DownloadAllCoordinator>(),
        _services.GetRequiredService<Rule34GalleryProvider>().SetCredentials,
        _services.GetRequiredService<PixivGalleryProvider>().SetSessionId,
        _services.GetRequiredService<PinterestGalleryProvider>().SetAccessToken,
        _services.GetRequiredService<ZerochanGalleryProvider>().SetUserName,
        () => CreateViewerMediaCache(),
        CreateLogger<GalleryImageViewerWindow>(),
        _services.GetRequiredService<IImageConverter>(),
        _services.GetRequiredService<IAnimatedImageDecoder>(),
        _services.GetRequiredService<IImageFilePreviewDecoder>(),
        _services.GetRequiredService<IWeightedCache<string, byte[]>>(),
        _services.GetRequiredService<IGalleryThumbnailRenderer>(),
        CreateXCaptureProviderBridge(),
        CreatePinterestCaptureProviderBridge(),
        CreateSiteCaptureProviderBridge("zerochan"),
        CreateSiteCaptureProviderBridge("rule34"),
        _services.GetRequiredService<AppThemeSettingsStore>());

    private WebCaptureProviderBridge CreateXCaptureProviderBridge()
    {
        var provider = _services.GetRequiredService<XWebViewGalleryProvider>();
        return new WebCaptureProviderBridge(
            provider,
            (json, includeQuoted) => provider.PublishCapturedPosts(json, includeQuoted),
            provider.DrainPendingDownloadPosts,
            () => new WebCaptureCounts(
                provider.CapturedPostCount,
                provider.CapturedImageCount,
                provider.PostsWithImagesCount));
    }

    private WebCaptureProviderBridge CreatePinterestCaptureProviderBridge()
    {
        var provider = _services.GetRequiredService<PinterestWebViewGalleryProvider>();
        return new WebCaptureProviderBridge(
            provider,
            (json, _) => provider.PublishCapturedPins(json),
            provider.DrainPendingDownloadPosts,
            () => new WebCaptureCounts(provider.CapturedPinCount, provider.CapturedImageCount));
    }

    private WebCaptureProviderBridge CreateSiteCaptureProviderBridge(string key)
    {
        var provider = _services.GetRequiredKeyedService<SiteWebViewGalleryProvider>(key);
        return new WebCaptureProviderBridge(
            provider,
            (json, _) => provider.PublishCapturedItems(json),
            provider.DrainPendingDownloadPosts,
            () => new WebCaptureCounts(provider.CapturedItemCount, provider.CapturedImageCount));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.Dispose();
        foreach (var provider in _ownedProviders)
            provider.Dispose();
    }
}
