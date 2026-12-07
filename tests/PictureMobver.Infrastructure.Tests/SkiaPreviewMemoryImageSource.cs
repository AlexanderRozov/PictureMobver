using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Imaging;
using SkiaSharp;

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
    }
