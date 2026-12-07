using PictureMobver.Application.Sources;
using PictureMobver.Application.Gallery;
using PictureMobver.Core.Abstractions;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.App.Composition;

/// <summary>
/// Desktop composition root. Concrete gallery adapters are created here rather than in Avalonia windows.
/// The X provider is supplied by the desktop host because its capture bridge is wired to the WebView UI.
/// </summary>
public sealed class DesktopComposition : IDisposable
{
    private readonly IDisposable[] _ownedProviders;
    private bool _disposed;

    private DesktopComposition(
        GallerySourceProviderRegistry galleryProviders,
        Rule34GalleryProvider rule34Provider,
        IDisposable[] ownedProviders)
    {
        GalleryProviders = galleryProviders;
        Rule34Provider = rule34Provider;
        SearchGalleryPage = new SearchGalleryPageUseCase(galleryProviders);
        _ownedProviders = ownedProviders;
    }

    public GallerySourceProviderRegistry GalleryProviders { get; }
    public Rule34GalleryProvider Rule34Provider { get; }
    public SearchGalleryPageUseCase SearchGalleryPage { get; }

    public static DesktopComposition Create(XWebViewGalleryProvider xProvider)
    {
        ArgumentNullException.ThrowIfNull(xProvider);

        var danbooru = new DanbooruGalleryProvider();
        var gelbooru = new GelbooruGalleryProvider();
        var e621 = new E621GalleryProvider();
        var yandere = new YandereGalleryProvider();
        var rule34 = new Rule34GalleryProvider();
        var ehentai = new EHentaiGalleryProvider();
        var wallhaven = new WallhavenGalleryProvider();
        var pixiv = new PixivGalleryProvider();
        var zerochan = new ZerochanGalleryProvider();

        IGallerySourceProvider[] providers =
        [
            danbooru,
            gelbooru,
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
        return new DesktopComposition(
            registry,
            rule34,
            [danbooru, gelbooru, e621, yandere, rule34, ehentai, wallhaven, pixiv, zerochan]);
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
