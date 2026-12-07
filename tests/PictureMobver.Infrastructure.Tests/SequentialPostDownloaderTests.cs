using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SequentialPostDownloaderTests
{
    private static readonly GalleryPost Post = new(
        "fake", 1, "https://example.test/p.jpg", "https://example.test/f.jpg", [], null, null, null, null, ".jpg");

    private class FakeProvider : IGallerySourceProvider
    {
        private readonly Func<int, CancellationToken, Task<string>> _download;

        public FakeProvider(Func<int, Task<string>> download)
            : this((call, _) => download(call)) { }

        public FakeProvider(Func<int, CancellationToken, Task<string>> download) => _download = download;

        public int Calls { get; protected set; }
        public string SourceId => "fake";
        public string DisplayName => "Fake";

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            _download(++Calls, cancellationToken);
    }

    private sealed class SingleImageProvider() : FakeProvider(_ => Task.FromResult("whole-gallery")), IGallerySingleImageProvider
    {
        public Task<string> DownloadSingleImageAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult("single-image");
        }
    }

    [Fact]
    public async Task Retries_until_the_download_succeeds()
    {
        var provider = new FakeProvider(call => call < 3
            ? throw new HttpRequestException("temporary failure")
            : Task.FromResult("file.jpg"));
        var downloader = new SequentialPostDownloader(retryDelay: TimeSpan.Zero);

        var result = await downloader.DownloadAsync(provider, Post, "dest");

        Assert.True(result.Succeeded);
        Assert.Equal("file.jpg", result.FilePath);
        Assert.Equal(3, result.Attempts);
    }

    [Fact]
    public async Task Does_not_retry_permanent_missing_media()
    {
        var provider = new FakeProvider(_ =>
            throw new HttpRequestException("HTTP 404", null, System.Net.HttpStatusCode.NotFound));
        var downloader = new SequentialPostDownloader(retryDelay: TimeSpan.Zero);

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
        var provider = new FakeProvider(_ => Task.FromResult("file.jpg"));
        var downloader = new SequentialPostDownloader(retryDelay: TimeSpan.Zero);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => downloader.DownloadAsync(provider, Post, "dest", cancellationToken: cancellation.Token));
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Attempt_timeout_is_retried_and_reported_as_transient()
    {
        var provider = new FakeProvider(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return "unreachable.jpg";
        });
        var downloader = new SequentialPostDownloader(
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
        var provider = new SingleImageProvider();
        var downloader = new SequentialPostDownloader(retryDelay: TimeSpan.Zero);

        var result = await downloader.DownloadAsync(provider, Post, "dest");

        Assert.Equal("single-image", result.FilePath);
    }
}
