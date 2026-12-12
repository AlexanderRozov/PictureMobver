using PictureMobver.Application.Gallery;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryThumbnailAcquisitionServiceTests
{
    [Fact]
    public async Task LoadViewerPreviewBytesAsync_UsesViewerEndpointForOriginalUrl()
    {
        var provider = new GalleryThumbnailAcquisitionTestProvider();
        var queue = new GalleryThumbnailAcquisitionTestQueue();
        var service = new GalleryThumbnailAcquisitionService(
            new PictureMobver.Application.Sources.GallerySourceProviderRegistry([provider]), queue);
        var post = GalleryThumbnailAcquisitionTestProvider.CreatePost();

        var bytes = await service.LoadViewerPreviewBytesAsync(post, post.FileUrl);

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(1, provider.ViewerOpenCount);
        Assert.Equal(0, provider.UrlOpenCount);
        Assert.Equal(1, queue.AcquireCount);
        Assert.Equal(1, queue.SuccessCount);
        Assert.Equal(0, queue.FailureCount);
    }

    [Fact]
    public async Task LoadViewerPreviewBytesAsync_UsesPreviewUrlForPreviewCandidate()
    {
        var provider = new GalleryThumbnailAcquisitionTestProvider();
        var queue = new GalleryThumbnailAcquisitionTestQueue();
        var service = new GalleryThumbnailAcquisitionService(
            new PictureMobver.Application.Sources.GallerySourceProviderRegistry([provider]), queue);

        var bytes = await service.LoadViewerPreviewBytesAsync(
            GalleryThumbnailAcquisitionTestProvider.CreatePost(),
            "https://example.test/preview.jpg");

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        Assert.Equal(0, provider.ViewerOpenCount);
        Assert.Equal(1, provider.UrlOpenCount);
        Assert.Equal(1, queue.SuccessCount);
    }

    [Fact]
    public async Task LoadViewerPreviewBytesAsync_RejectsHtmlAndReportsFailure()
    {
        var provider = new GalleryThumbnailAcquisitionTestProvider
        {
            Response = System.Text.Encoding.UTF8.GetBytes("<html>challenge</html>")
        };
        var queue = new GalleryThumbnailAcquisitionTestQueue();
        var service = new GalleryThumbnailAcquisitionService(
            new PictureMobver.Application.Sources.GallerySourceProviderRegistry([provider]), queue);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.LoadViewerPreviewBytesAsync(
                GalleryThumbnailAcquisitionTestProvider.CreatePost(),
                "https://example.test/original.jpg"));

        Assert.Equal(1, queue.FailureCount);
        Assert.Equal(0, queue.SuccessCount);
    }

    [Fact]
    public async Task LoadViewerPreviewBytesAsync_RejectsResponseAboveViewerLimit()
    {
        var provider = new GalleryThumbnailAcquisitionTestProvider { Response = new byte[32 * 1024 * 1024 + 1] };
        var queue = new GalleryThumbnailAcquisitionTestQueue();
        var service = new GalleryThumbnailAcquisitionService(
            new PictureMobver.Application.Sources.GallerySourceProviderRegistry([provider]), queue);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.LoadViewerPreviewBytesAsync(
                GalleryThumbnailAcquisitionTestProvider.CreatePost(),
                "https://example.test/original.jpg"));

        Assert.Contains("32 MB", exception.Message);
        Assert.Equal(1, queue.FailureCount);
    }

    [Fact]
    public async Task LoadViewerPreviewBytesAsync_DoesNotReportFailureForCancellation()
    {
        var provider = new GalleryThumbnailAcquisitionTestProvider();
        var queue = new GalleryThumbnailAcquisitionTestQueue();
        var service = new GalleryThumbnailAcquisitionService(
            new PictureMobver.Application.Sources.GallerySourceProviderRegistry([provider]), queue);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.LoadViewerPreviewBytesAsync(
                GalleryThumbnailAcquisitionTestProvider.CreatePost(),
                "https://example.test/original.jpg",
                cancellation.Token));

        Assert.Equal(0, queue.AcquireCount);
        Assert.Equal(0, queue.FailureCount);
    }
}
