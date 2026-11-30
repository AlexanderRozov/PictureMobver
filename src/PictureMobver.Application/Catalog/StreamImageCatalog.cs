using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;

namespace PictureMobver.Application.Catalog;

/// <summary>Application use case for enumerating an image source without materializing it.</summary>
public sealed class StreamImageCatalog(ImageSourceProviderRegistry providers)
{
    public IAsyncEnumerable<ImageAsset> ExecuteAsync(ImageSourceRequest request, CancellationToken cancellationToken = default)
    {
        var separator = request.SourceId.IndexOf(':');
        var providerId = separator > 0 ? request.SourceId[..separator] : request.SourceId;
        return providers.GetRequired(providerId).EnumerateAsync(request, cancellationToken);
    }
}
