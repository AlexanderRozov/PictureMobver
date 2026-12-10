using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class SequentialTestSingleImageProvider : FakeProvider, IGallerySourceProvider
{
    public override ProviderCapabilities Capabilities => ProviderCapabilities.Legacy with { SupportsSingleImageDownload = true };

    Task<string> IGallerySourceProvider.DownloadSingleImageAsync(
        GalleryPost post, string destinationDirectory, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult("single-image");
    }
}
