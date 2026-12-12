using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using PictureMobver.Application.Sources;
using PictureMobver.Application.Catalog;
using PictureMobver.Infrastructure.Caching;
using PictureMobver.Infrastructure.Duplicates;
using PictureMobver.Infrastructure.Media;
using PictureMobver.Infrastructure.Tags;
using PictureMobver.Infrastructure.Gallery;
using PictureMobver.Infrastructure.Imaging;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Tags;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Duplicates;
using PictureMobver.Core.Media;
using PictureMobver.Core.Tags;
using PictureMobver.Infrastructure.Files;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Gallery;
using PictureMobver.App.Features.LocalLibrary;
using PictureMobver.Infrastructure.Diagnostics;
using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Sources.XProvider;
using PictureMobver.Infrastructure.Sources.Rule34;
using PictureMobver.Infrastructure.Sources.Zerochan;
using PictureMobver.Infrastructure.Sources.Pixiv;
using PictureMobver.Infrastructure.Sources.Pinterest;
using PictureMobver.Infrastructure.Sources.SiteWebView;
using PictureMobver.Infrastructure.Sources.Danboru;
using PictureMobver.Infrastructure.Sources.Gelboru;
using PictureMobver.Infrastructure.Sources.Yandere;
using PictureMobver.Infrastructure.Sources.WallHeaven;
using PictureMobver.Infrastructure.Sources.Safeboru;
using PictureMobver.Infrastructure.Sources.Konchan;
using PictureMobver.Infrastructure.Sources.EHentai;
using PictureMobver.Infrastructure.Sources.E621;
using PictureMobver.Application.Gallery.Download;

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
        XWebViewGalleryProvider xProvider,
        GalleryProviderSettingsStore? providerSettingsStore = null)
    {
        ArgumentNullException.ThrowIfNull(xProvider);
        providerSettingsStore ??= new GalleryProviderSettingsStore();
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
        IMediaFileStore mediaFileStore = new AtomicMediaFileStore();
        var searchGalleryPage = new SearchGalleryPageUseCase(registry);
        var gallerySearch = new GallerySearchService(searchGalleryPage);
        var galleryTags = new GalleryLocalTagService(mediaLibraryRepository, mediaAssetRegistrar, tagRepository);
        var thumbnailAcquisition = new GalleryThumbnailAcquisitionService(registry, queue);
        var imageConverter = new SkiaImageConverter();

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
        services.AddSingleton<IFileSortService>(new FileSortService());
        services.AddSingleton(sourceProvider);
        services.AddSingleton(catalog);
        services.AddSingleton(previewProvider);
        services.AddSingleton(duplicateRepository);
        services.AddSingleton<IDuplicateIndexRepository>(duplicateRepository);
        services.AddSingleton<IMediaLibraryRepository>(mediaLibraryRepository);
        services.AddSingleton<IMediaAssetRegistrar>(mediaAssetRegistrar);
        services.AddSingleton<ITagRepository>(tagRepository);
        services.AddSingleton(mediaSearchRepository);
        services.AddSingleton<IGalleryDownloadQueue>(queue);
        services.AddSingleton<IGalleryDownloadOutcomeRecorder>(outcomeJournal);
        services.AddSingleton<IMediaFileStore>(mediaFileStore);
        services.AddSingleton(postDownloader);
        services.AddSingleton(downloadAllCoordinator);
        services.AddSingleton(downloadAllSettingsStore);
        services.AddSingleton(localGalleryFileIndexFactory);
        services.AddSingleton(galleryThumbnailCoordinator);
        services.AddSingleton<IDuplicateScanner>(duplicateScanner);
        services.AddSingleton(searchGalleryPage);
        services.AddSingleton(gallerySearch);
        services.AddSingleton(galleryTags);
        services.AddSingleton(thumbnailAcquisition);
        services.AddSingleton(imageConverter);
        services.AddSingleton(new AssignTagsUseCase(tagRepository));
        services.AddSingleton(new RemoveTagsUseCase(tagRepository));
        services.AddSingleton(new GetOrCreateTagUseCase(tagRepository));

        var serviceProvider = services.BuildServiceProvider();
        IDisposable[] ownedProviders =
        [
            danbooru, gelbooru, safebooru, konachan, e621, yandere, rule34, ehentai,
            wallhaven, pixiv, pinterest, pinterestWebView, zerochan, zerochanWebView, rule34WebView
        ];

        return new DesktopComposition(serviceProvider, ownedProviders);
    }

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
            _services.GetRequiredService<GetOrCreateTagUseCase>());

    internal GalleryController CreateGalleryController(
        GalleryView view,
        Window owner,
        Func<string, Task<string?>> pickFolder,
        IGalleryBrowserSessionStore browserStore) =>
        new(
            view,
            owner,
            pickFolder,
            CreateGalleryControllerServices(browserStore),
            _services.GetRequiredService<XWebViewGalleryProvider>(),
            _services.GetRequiredService<PinterestWebViewGalleryProvider>(),
            _services.GetRequiredKeyedService<SiteWebViewGalleryProvider>("zerochan"),
            _services.GetRequiredKeyedService<SiteWebViewGalleryProvider>("rule34"));

    private ViewerMediaDiskCache CreateViewerMediaCache(long capacityBytes = 768L * 1024 * 1024) =>
        new(_services.GetRequiredService<IMediaFileStore>(), capacityBytes);

    private ILogger<T> CreateLogger<T>() => PictureMobverLogging.CreateLogger<T>();

    private GalleryControllerServices CreateGalleryControllerServices(IGalleryBrowserSessionStore browserStore) => new(
        new GalleryBrowserSessionCoordinator(browserStore),
        new GalleryBrowserNavigationState(),
        new AsyncPauseGate(),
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
        _services.GetRequiredService<SkiaImageConverter>());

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
