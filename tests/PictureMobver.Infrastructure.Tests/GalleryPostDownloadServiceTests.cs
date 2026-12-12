using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryPostDownloadServiceTests
{
    private static readonly GalleryPost Post = new(
        "fake", 1, "https://example.test/p.jpg", "https://example.test/f.jpg", [], null, null, null, null, ".jpg");

    [Fact]
    public async Task Retries_until_the_download_succeeds()
    {
        var provider = new SequentialTestFakeProvider(call => call < 3
            ? throw new HttpRequestException("temporary failure")
            : Task.FromResult("file.jpg"));
        var downloader = new GalleryPostDownloadService(retryDelay: TimeSpan.Zero);

        var result = await downloader.DownloadAsync(provider, Post, "dest");

        Assert.True(result.Succeeded);
        Assert.Equal("file.jpg", result.FilePath);
        Assert.Equal(3, result.Attempts);
    }

    [Fact]
    public async Task Does_not_retry_permanent_missing_media()
    {
        var provider = new SequentialTestFakeProvider(_ =>
            throw new HttpRequestException("HTTP 404", null, System.Net.HttpStatusCode.NotFound));
        var downloader = new GalleryPostDownloadService(retryDelay: TimeSpan.Zero);

        var result = await downloader.DownloadAsync(provider, Post, "dest");

        Assert.False(result.Succeeded);
        Assert.Equal(1, provider.Calls);
        Assert.Equal(DownloadFailureCategory.Missing, result.FailureCategory);
        Assert.NotNull(result.ApplicationError);
        Assert.Equal(ErrorKind.NotFound, result.ApplicationError.Kind);
    }

    [Fact]
    public async Task Cancellation_is_not_retried()
    {
        var provider = new SequentialTestFakeProvider(_ => Task.FromResult("file.jpg"));
        var downloader = new GalleryPostDownloadService(retryDelay: TimeSpan.Zero);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => downloader.DownloadAsync(provider, Post, "dest", cancellationToken: cancellation.Token));
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Attempt_timeout_is_retried_and_reported_as_transient()
    {
        var provider = new SequentialTestFakeProvider(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return "unreachable.jpg";
        });
        var downloader = new GalleryPostDownloadService(
            maxAttempts: 2, retryDelay: TimeSpan.Zero, attemptTimeout: TimeSpan.FromMilliseconds(20));

        var result = await downloader.DownloadAsync(provider, Post, "dest");

        Assert.False(result.Succeeded);
        Assert.Equal(2, provider.Calls);
        Assert.Equal(DownloadFailureCategory.Transient, result.FailureCategory);
        Assert.Equal(ErrorKind.Transient, result.ApplicationError?.Kind);
    }

    [Fact]
    public async Task Single_image_providers_download_one_image_instead_of_the_whole_post()
    {
        var provider = new SequentialTestSingleImageProvider();
        var downloader = new GalleryPostDownloadService(retryDelay: TimeSpan.Zero);

        var result = await downloader.DownloadAsync(provider, Post, "dest");

        Assert.Equal("single-image", result.FilePath);
    }
}
