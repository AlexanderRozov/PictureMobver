using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests.Integration;

public sealed class LiveGalleryFactAttribute : FactAttribute
{
    public LiveGalleryFactAttribute()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS"),
                "1",
                StringComparison.Ordinal))
        {
            Skip = "Set PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1 to run tests against the live Danbooru API and CDN.";
        }
    }
}
