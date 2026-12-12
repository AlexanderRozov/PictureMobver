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
using PictureMobver.Infrastructure.Files;
using PictureMobver.Infrastructure.Sources;
using PictureMobver.App.Configuration;
using PictureMobver.App.Features.Gallery;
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
/// Desktop composition root. Concrete gallery adapters are created here rather than in Avalonia windows.
/// The X provider is supplied by the desktop host because its capture bridge is wired to the WebView UI.
/// </summary>
public sealed class DesktopComposition : IDisposable
{
    private readonly IDisposable[] _ownedProviders;
    private bool _disposed;
    public SkiaImageConverter ImageConverter { get; } = new();

    private DesktopComposition(
        GallerySourceProviderRegistry galleryProviders,
        Rule34GalleryProvider rule34Provider,
        PixivGalleryProvider pixivProvider,
        PinterestGalleryProvider pinterestProvider,
        PinterestWebViewGalleryProvider pinterestWebViewProvider,
        ZerochanGalleryProvider zerochanProvider,
        SiteWebViewGalleryProvider zerochanWebViewProvider,
        SiteWebViewGalleryProvider rule34WebViewProvider,
        IFileSortService fileSortService,
        GalleryProviderSettingsStore providerSettingsStore,
        IDisposable[] ownedProviders,
        LocalFolderImageSourceProvider sourceProvider,
        StreamImageCatalog catalog,
        IImagePreviewProvider previewProvider,
        SqliteDuplicateIndexRepository duplicateRepository,
        SqliteMediaLibraryRepository mediaLibraryRepository,
        IMediaAssetRegistrar mediaAssetRegistrar,
        SqliteTagRepository tagRepository,
        SqliteMediaSearchRepository mediaSearchRepository,
        IGalleryDownloadQueue galleryQueue,
        IGalleryDownloadOutcomeRecorder galleryOutcomeJournal,
        IMediaFileStore mediaFileStore,
        GalleryPostDownloadService postDownloader,
        DownloadAllCoordinator downloadAllCoordinator,
        IDownloadAllSettingsStore downloadAllSettingsStore,
        ILocalGalleryFileIndexFactory localGalleryFileIndexFactory,
        GalleryThumbnailCoordinator galleryThumbnailCoordinator,
        IDuplicateScanner duplicateScanner)
    {
        GalleryProviders = galleryProviders;
        Rule34Provider = rule34Provider;
        PixivProvider = pixivProvider;
        PinterestProvider = pinterestProvider;
        PinterestWebViewProvider = pinterestWebViewProvider;
        ZerochanProvider = zerochanProvider;
        ZerochanWebViewProvider = zerochanWebViewProvider;
        Rule34WebViewProvider = rule34WebViewProvider;
        FileSortService = fileSortService;
        ProviderSettingsStore = providerSettingsStore;
        SearchGalleryPage = new SearchGalleryPageUseCase(galleryProviders);
        GallerySearch = new GallerySearchService(SearchGalleryPage);
        _ownedProviders = ownedProviders;
        SourceProvider = sourceProvider;
        Catalog = catalog;
        PreviewProvider = previewProvider;
        DuplicateRepository = duplicateRepository;
        MediaLibraryRepository = mediaLibraryRepository;
        MediaAssetRegistrar = mediaAssetRegistrar;
        TagRepository = tagRepository;
        GalleryTags = new GalleryLocalTagService(mediaLibraryRepository, mediaAssetRegistrar, tagRepository);
        AssignTags = new AssignTagsUseCase(tagRepository);
        RemoveTags = new RemoveTagsUseCase(tagRepository);
        SearchTags = new SearchTagsUseCase(tagRepository);
        GetOrCreateTag = new GetOrCreateTagUseCase(tagRepository);
        MediaSearchRepository = mediaSearchRepository;
        GalleryQueue = galleryQueue;
        GalleryOutcomeJournal = galleryOutcomeJournal;
        MediaFileStore = mediaFileStore;
        PostDownloader = postDownloader;
        DownloadAllCoordinator = downloadAllCoordinator;
        DownloadAllSettingsStore = downloadAllSettingsStore;
        LocalGalleryFileIndexFactory = localGalleryFileIndexFactory;
        GalleryThumbnailCoordinator = galleryThumbnailCoordinator;
        GalleryThumbnailAcquisition = new GalleryThumbnailAcquisitionService(galleryProviders, galleryQueue);
        DuplicateScanner = duplicateScanner;
    }

    public GallerySourceProviderRegistry GalleryProviders { get; }
    public Rule34GalleryProvider Rule34Provider { get; }
    public PixivGalleryProvider PixivProvider { get; }
    public PinterestGalleryProvider PinterestProvider { get; }
    public PinterestWebViewGalleryProvider PinterestWebViewProvider { get; }
    public ZerochanGalleryProvider ZerochanProvider { get; }
    public SiteWebViewGalleryProvider ZerochanWebViewProvider { get; }
    public SiteWebViewGalleryProvider Rule34WebViewProvider { get; }
    public IFileSortService FileSortService { get; }
    public GalleryProviderSettingsStore ProviderSettingsStore { get; }
    public SearchGalleryPageUseCase SearchGalleryPage { get; }
    public GallerySearchService GallerySearch { get; }

    public ILogger<T> CreateLogger<T>() => PictureMobverLogging.CreateLogger<T>();
    public LocalFolderImageSourceProvider SourceProvider { get; }
    public StreamImageCatalog Catalog { get; }
    public IImagePreviewProvider PreviewProvider { get; }
    public SqliteDuplicateIndexRepository DuplicateRepository { get; }
    public SqliteMediaLibraryRepository MediaLibraryRepository { get; }
    public IMediaAssetRegistrar MediaAssetRegistrar { get; }
    public SqliteTagRepository TagRepository { get; }
    public GalleryLocalTagService GalleryTags { get; }
    public AssignTagsUseCase AssignTags { get; }
    public RemoveTagsUseCase RemoveTags { get; }
    public SearchTagsUseCase SearchTags { get; }
    public GetOrCreateTagUseCase GetOrCreateTag { get; }
    public SqliteMediaSearchRepository MediaSearchRepository { get; }
    public IGalleryDownloadQueue GalleryQueue { get; }
    public IGalleryDownloadOutcomeRecorder GalleryOutcomeJournal { get; }
    public IMediaFileStore MediaFileStore { get; }
    public GalleryPostDownloadService PostDownloader { get; }
    public DownloadAllCoordinator DownloadAllCoordinator { get; }
    public IDownloadAllSettingsStore DownloadAllSettingsStore { get; }
    public ILocalGalleryFileIndexFactory LocalGalleryFileIndexFactory { get; }
    public GalleryThumbnailCoordinator GalleryThumbnailCoordinator { get; }
    public GalleryThumbnailAcquisitionService GalleryThumbnailAcquisition { get; }
    public IDuplicateScanner DuplicateScanner { get; }

    /// <summary>Creates a viewer-scoped cache. Ownership transfers to the viewer window, which disposes it on close.</summary>
    public ViewerMediaDiskCache CreateViewerMediaCache(long capacityBytes = 768L * 1024 * 1024) =>
        new(MediaFileStore, capacityBytes);

    internal GalleryControllerServices CreateGalleryControllerServices(IGalleryBrowserSessionStore browserStore) => new(
        new GalleryBrowserSessionCoordinator(browserStore),
        new GalleryBrowserNavigationState(),
        ProviderSettingsStore,
        GalleryProviders,
        LocalGalleryFileIndexFactory,
        GalleryQueue,
        GalleryOutcomeJournal,
        MediaFileStore,
        GallerySearch,
        SearchGalleryPage,
        GalleryTags,
        GalleryThumbnailCoordinator,
        GalleryThumbnailAcquisition,
        DownloadAllSettingsStore,
        DownloadAllCoordinator,
        Rule34Provider.SetCredentials,
        PixivProvider.SetSessionId,
        PinterestProvider.SetAccessToken,
        ZerochanProvider.SetUserName,
        () => CreateViewerMediaCache(),
        CreateLogger<GalleryImageViewerWindow>(),
        ImageConverter);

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
        var downloadAllSettingsStore = new JsonDownloadAllSettingsStore();
        var localGalleryFileIndexFactory = new LocalGalleryFileIndexFactory();
        var galleryThumbnailCoordinator = new GalleryThumbnailCoordinator();
        var duplicateRepository = new SqliteDuplicateIndexRepository();
        var mediaLibraryRepository = new SqliteMediaLibraryRepository();
        var mediaAssetRegistrar = new MediaAssetRegistrar(mediaLibraryRepository);
        var tagRepository = new SqliteTagRepository();
        var mediaSearchRepository = new SqliteMediaSearchRepository();
        return new DesktopComposition(
            registry,
            rule34,
            pixiv,
            pinterest,
            pinterestWebView,
            zerochan,
            zerochanWebView,
            rule34WebView,
            new FileSortService(),
            providerSettingsStore,
            [danbooru, gelbooru, safebooru, konachan, e621, yandere, rule34, ehentai, wallhaven, pixiv, pinterest, pinterestWebView, zerochan, zerochanWebView, rule34WebView],
            sourceProvider,
            catalog,
            previewProvider,
            duplicateRepository,
            mediaLibraryRepository,
            mediaAssetRegistrar,
            tagRepository,
            mediaSearchRepository,
            queue,
            outcomeJournal,
            new AtomicMediaFileStore(),
            postDownloader,
            downloadAllCoordinator,
            downloadAllSettingsStore,
            localGalleryFileIndexFactory,
            galleryThumbnailCoordinator,
            new DuplicateScanner(repository: duplicateRepository));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (var provider in _ownedProviders)
            provider.Dispose();
    }
}
