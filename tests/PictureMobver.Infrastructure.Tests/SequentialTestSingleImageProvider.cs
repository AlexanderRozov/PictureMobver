using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class SequentialTestSingleImageProvider : FakeProvider, IGallerySingleImageProvider
{
    public Task<string> DownloadSingleImageAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult("single-image");
    }
}
