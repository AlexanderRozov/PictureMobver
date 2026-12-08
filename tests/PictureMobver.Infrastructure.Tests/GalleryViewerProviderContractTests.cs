using PictureMobver.Core.Abstractions;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryViewerProviderContractTests
{
    [Fact]
    public void Every_concrete_gallery_source_implements_the_explicit_viewer_contract()
    {
        var missing = typeof(EHentaiGalleryProvider).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } &&
                           typeof(IGallerySourceProvider).IsAssignableFrom(type))
            .Where(type => !typeof(IViewerMediaProvider).IsAssignableFrom(type))
            .Select(type => type.FullName)
            .ToArray();

        Assert.Empty(missing);
    }
}
