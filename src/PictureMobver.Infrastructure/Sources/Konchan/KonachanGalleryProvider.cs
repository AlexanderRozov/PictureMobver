using PictureMobver.Infrastructure.Sources.ProvidersBase;

namespace PictureMobver.Infrastructure.Sources.Konchan;

/// <summary>Konachan Moebooru JSON API adapter.</summary>
public sealed class KonachanGalleryProvider : MoebooruGalleryProviderBase
{
    public KonachanGalleryProvider(HttpClient? client = null, string baseUrl = "https://konachan.com")
        : base("konachan", "Konachan", baseUrl, client)
    {
    }
}
