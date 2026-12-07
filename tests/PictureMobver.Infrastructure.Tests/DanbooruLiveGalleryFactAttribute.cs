using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;
using System.Net;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class DanbooruLiveGalleryFactAttribute : FactAttribute
{
    public DanbooruLiveGalleryFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS"), "1", StringComparison.Ordinal))
            Skip = "Set PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1 to run real network integration tests against Danbooru.";
    }
}
