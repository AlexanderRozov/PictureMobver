using System.Net;
using PictureMobver.Application.Gallery;\nusing PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryDownloadProviderAdapterTests
{
    private static readonly GalleryPost Post = new(
        "fake", 1, "https://example.test/preview.png", "https://example.test/original.png",
        [], 2, 2, 10, null, ".png");

    [Fact]
    public async Task Converts_provider_http_failure_to_typed_result_and_preserves_retry_metadata()
    {
        var retryAfter = TimeSpan.FromSeconds(12);
        var provider = new FakeProvider(new GalleryHttpException(
            "rate limited", HttpStatusCode.TooManyRequests, retryAfter));
        var adapter = new GalleryDownloadProviderAdapter();

        var attempt = await adapter.DownloadAsync(provider, Post, Path.GetTempPath(), null);

        Assert.True(attempt.Result.IsFailure);
        Assert.Equal(ErrorKind.RateLimited, attempt.Result.Error!.Kind);
        Assert.Equal(DownloadFailureCategory.RateLimited, attempt.FailureInfo!.Category);
        Assert.Equal(retryAfter, attempt.FailureInfo.RetryAfterDelay);
        Assert.Equal(HttpStatusCode.TooManyRequests, attempt.StatusCode);
    }

    [Fact]
    public async Task Converts_not_found_to_not_found_error()
    {
        var provider = new FakeProvider(new HttpRequestException("not found", null, HttpStatusCode.NotFound));
        var adapter = new GalleryDownloadProviderAdapter();

        var attempt = await adapter.DownloadAsync(provider, Post, Path.GetTempPath(), null);

        Assert.True(attempt.Result.IsFailure);
        Assert.Equal(ErrorKind.NotFound, attempt.Result.Error!.Kind);
        Assert.Equal(HttpStatusCode.NotFound, attempt.StatusCode);
    }

    [Fact]
    public async Task Propagates_caller_cancellation_without_converting_it_to_result()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var provider = new FakeProvider(new OperationCanceledException(cancellation.Token));
        var adapter = new GalleryDownloadProviderAdapter();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            adapter.DownloadAsync(provider, Post, Path.GetTempPath(), null, cancellation.Token));
    }

    private sealed class FakeProvider(Exception failure) : IGallerySourceProvider
    {
        public string SourceId => "fake";
        public string DisplayName => "Fake";

        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GallerySearchPage([], request.Page, false));

        public Task<IReadOnlyList<string>> SuggestTagsAsync(
            string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream());

        public Task<string> DownloadAsync(
            GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            Task.FromException<string>(failure);
    }
}
