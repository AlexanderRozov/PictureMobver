using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class SkiaPreviewMemoryImageSource(byte[] bytes) : IImageSourceProvider
{
    public string ProviderId => "test";

    public async IAsyncEnumerable<ImageAsset> EnumerateAsync(
        ImageSourceRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        yield return CreateAsset("test.png");
        await Task.CompletedTask;
    }

    public ValueTask<Stream> OpenReadAsync(ImageAsset asset, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false));
    }

    private static ImageAsset CreateAsset(string fileName) =>
        new(
            Id: Guid.NewGuid().ToString(),
            SourceId: "test",
            DisplayName: fileName,
            ContentType: "image/png",
            SizeBytes: null,
            LastModified: null,
            LocalPath: null);
}
