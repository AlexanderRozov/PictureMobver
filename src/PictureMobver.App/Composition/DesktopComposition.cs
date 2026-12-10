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
using PictureMobver.Infrastructure.Diagnostics;
using Microsoft.Extensions.Logging;
using PictureMobver.Infrastructure.Sources.XProvider;
using PictureMobver.Infrastructure.Sources.Rule34;
using PictureMobver.Infrastructure.Sources.Zerochan;
using PictureMobver.Infrastructure.Sources.Pixiv;
using PictureMobver.Infrastructure.Sources.Danboru;
using PictureMobver.Infrastructure.Sources.Gelboru;
using PictureMobver.Infrastructure.Sources.Yandere;
using PictureMobver.Infrastructure.Sources.WallHeaven;
using PictureMobver.Infrastructure.Sources.Safeboru;
using PictureMobver.Infrastructure.Sources.Konchan;
using PictureMobver.Infrastructure.Sources.EHentai;
using PictureMobver.Infrastructure.Sources.E621;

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
        ZerochanGalleryProvider zerochanProvider,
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
        GalleryDownloadQueue galleryQueue,
        GalleryDownloadOutcomeJournal galleryOutcomeJournal,
        IMediaFileStore mediaFileStore,
        SequentialPostDownloader postDownloader,
        IDuplicateScanner duplicateScanner)
    {
        GalleryProviders = galleryProviders;
        Rule34Provider = rule34Provider;
        PixivProvider = pixivProvider;
        ZerochanProvider = zerochanProvider;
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
        AssignTags = new AssignTagsUseCase(tagRepository);
        RemoveTags = new RemoveTagsUseCase(tagRepository);
        SearchTags = new SearchTagsUseCase(tagRepository);
        GetOrCreateTag = new GetOrCreateTagUseCase(tagRepository);
        MediaSearchRepository = mediaSearchRepository;
        GalleryQueue = galleryQueue;
        GalleryOutcomeJournal = galleryOutcomeJournal;
        MediaFileStore = mediaFileStore;
        PostDownloader = postDownloader;
        DuplicateScanner = duplicateScanner;
    }

    public GallerySourceProviderRegistry GalleryProviders { get; }
    public Rule34GalleryProvider Rule34Provider { get; }
    public PixivGalleryProvider PixivProvider { get; }
    public ZerochanGalleryProvider ZerochanProvider { get; }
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
    public AssignTagsUseCase AssignTags { get; }
    public RemoveTagsUseCase RemoveTags { get; }
    public SearchTagsUseCase SearchTags { get; }
    public GetOrCreateTagUseCase GetOrCreateTag { get; }
    public SqliteMediaSearchRepository MediaSearchRepository { get; }
    public GalleryDownloadQueue GalleryQueue { get; }
    public GalleryDownloadOutcomeJournal GalleryOutcomeJournal { get; }
    public IMediaFileStore MediaFileStore { get; }
    public SequentialPostDownloader PostDownloader { get; }
    public IDuplicateScanner DuplicateScanner { get; }

    /// <summary>Creates a viewer-scoped cache. Ownership transfers to the viewer window, which disposes it on close.</summary>
    public ViewerMediaDiskCache CreateViewerMediaCache(long capacityBytes = 768L * 1024 * 1024) =>
        new(MediaFileStore, capacityBytes);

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
        var zerochan = new ZerochanGalleryProvider(userName: providerSettings.ZerochanUserName);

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
            zerochan
        ];

        var registry = new GallerySourceProviderRegistry(providers);
        var sourceProvider = new LocalFolderImageSourceProvider();
        var imageProviders = new ImageSourceProviderRegistry([sourceProvider]);
        var catalog = new StreamImageCatalog(imageProviders);
        IImagePreviewProvider previewProvider = new CachedImagePreviewProvider(
            new SkiaImagePreviewProvider(sourceProvider, maxConcurrentDecodes: 2));
        var queue = new GalleryDownloadQueue();
        var outcomeJournal = new GalleryDownloadOutcomeJournal();
        var duplicateRepository = new SqliteDuplicateIndexRepository();
        var mediaLibraryRepository = new SqliteMediaLibraryRepository();
        var mediaAssetRegistrar = new MediaAssetRegistrar(mediaLibraryRepository);
        var tagRepository = new SqliteTagRepository();
        var mediaSearchRepository = new SqliteMediaSearchRepository();
        return new DesktopComposition(
            registry,
            rule34,
            pixiv,
            zerochan,
            new FileSortService(),
            providerSettingsStore,
            [danbooru, gelbooru, safebooru, konachan, e621, yandere, rule34, ehentai, wallhaven, pixiv, zerochan],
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
            new SequentialPostDownloader(),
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
