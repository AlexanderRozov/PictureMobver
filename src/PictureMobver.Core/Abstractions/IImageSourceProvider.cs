using PictureMobver.Core.Models;

namespace PictureMobver.Core.Abstractions;

/// <summary>Provides images from a local folder, remote gallery, social network, or another source.</summary>
public interface IImageSourceProvider
{
    string ProviderId { get; }
    IAsyncEnumerable<ImageAsset> EnumerateAsync(ImageSourceRequest request, CancellationToken cancellationToken = default);
    ValueTask<Stream> OpenReadAsync(ImageAsset asset, CancellationToken cancellationToken = default);
}
