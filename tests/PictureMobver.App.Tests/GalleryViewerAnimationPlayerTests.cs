using PictureMobver.Application.Imaging;
using PictureMobver.Core.Models;
using Xunit;

namespace PictureMobver.App.Tests;

public sealed class GalleryViewerAnimationPlayerTests
{
    [Fact]
    public async Task Older_load_is_cancelled_when_a_newer_load_replaces_it()
    {
        var firstMetadataStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstMetadata = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var decoder = new ControlledAnimatedImageDecoder(firstMetadataStarted, releaseFirstMetadata);
        using var player = new GalleryViewerAnimationPlayer(
            new GalleryViewerImagePresenter(new UnusedImageFilePreviewDecoder()), decoder);

        var firstPath = Path.GetTempFileName();
        var secondPath = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(firstPath, [1]);
            await File.WriteAllBytesAsync(secondPath, [2]);

            var firstLoad = player.TryLoadAsync(firstPath, CancellationToken.None);
            await firstMetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var secondResult = await player.TryLoadAsync(secondPath, CancellationToken.None);
            Assert.Null(secondResult);

            releaseFirstMetadata.SetResult();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstLoad);
            Assert.False(player.CanPlay);
            Assert.Equal(0, player.FrameCount);
        }
        finally
        {
            releaseFirstMetadata.TrySetResult();
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    private sealed class UnusedImageFilePreviewDecoder : IImageFilePreviewDecoder
    {
        public Task<ImagePreview> DecodeFileAsync(string path, int maxWidth, int maxHeight, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This test never decodes image previews.");

        public Task<ImagePreview> DecodeAsync(ReadOnlyMemory<byte> encodedImage, int maxWidth, int maxHeight, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This test never decodes image previews.");
    }

    private sealed class ControlledAnimatedImageDecoder(
        TaskCompletionSource firstMetadataStarted,
        TaskCompletionSource releaseFirstMetadata) : IAnimatedImageDecoder
    {
        public AnimatedImageMetadata? TryGetMetadata(Stream encodedStream)
        {
            var marker = encodedStream.ReadByte();
            if (marker == 1)
            {
                firstMetadataStarted.SetResult();
                releaseFirstMetadata.Task.GetAwaiter().GetResult();
                return new AnimatedImageMetadata(
                    1, 1, "Gif", 0,
                    [new AnimatedImageFrame(100, 0), new AnimatedImageFrame(100, 1)]);
            }

            return null;
        }

        public byte[] DecodeFrameToPng(byte[] encodedImage, int encodedLength, int frameIndex) =>
            throw new InvalidOperationException("A superseded animation load must not decode frames.");
    }
}
