using System.Net;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Results;

namespace PictureMobver.Infrastructure.Tests;

public sealed class DownloadFailureClassifierTests
{
    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout, DownloadFailureCategory.Transient)]
    [InlineData(HttpStatusCode.TooManyRequests, DownloadFailureCategory.RateLimited)]
    [InlineData((HttpStatusCode)509, DownloadFailureCategory.RateLimited)]
    [InlineData(HttpStatusCode.NotFound, DownloadFailureCategory.Missing)]
    [InlineData(HttpStatusCode.Gone, DownloadFailureCategory.Missing)]
    [InlineData(HttpStatusCode.Forbidden, DownloadFailureCategory.Rejected)]
    [InlineData(HttpStatusCode.InternalServerError, DownloadFailureCategory.Transient)]
    public void Classifies_http_status_codes(HttpStatusCode status, DownloadFailureCategory expected)
    {
        var exception = new HttpRequestException("test", null, status);
        Assert.Equal(expected, DownloadFailureClassifier.Classify(exception).Category);
    }

    [Fact]
    public void Cancellation_is_not_classified_as_retryable_failure()
    {
        var exception = new OperationCanceledException("user cancelled");
        Assert.Throws<OperationCanceledException>(() => DownloadFailureClassifier.Classify(exception));
    }

    [Theory]
    [InlineData(DownloadFailureCategory.Transient, ErrorKind.Transient)]
    [InlineData(DownloadFailureCategory.RateLimited, ErrorKind.RateLimited)]
    [InlineData(DownloadFailureCategory.Missing, ErrorKind.NotFound)]
    [InlineData(DownloadFailureCategory.Rejected, ErrorKind.Rejected)]
    [InlineData(DownloadFailureCategory.LocalIo, ErrorKind.Storage)]
    public void Maps_download_failure_to_application_error(DownloadFailureCategory category, ErrorKind expected)
    {
        var failure = new DownloadFailureInfo(category, null, null, "failure");
        Assert.Equal(expected, failure.ToError().Kind);
    }

    [Fact]
    public void Classifies_attempt_timeout_as_transient()
    {
        var failure = DownloadFailureClassifier.Classify(new TimeoutException("attempt timed out"));
        Assert.Equal(DownloadFailureCategory.Transient, failure.Category);
        Assert.True(failure.IsRetryable);
    }

    [Fact]
    public void Preserves_retry_after_metadata()
    {
        var exception = new GalleryHttpException(
            "rate limited", HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(9));
        var failure = DownloadFailureClassifier.Classify(exception);

        Assert.Equal(DownloadFailureCategory.RateLimited, failure.Category);
        Assert.Equal(TimeSpan.FromSeconds(9), failure.RetryAfterDelay);
    }

    [Fact]
    public void Distinguishes_local_io_from_transport_interruption()
    {
        var networkFailure = DownloadFailureClassifier.Classify(
            new IOException("connection reset"), DownloadFailureStage.Transport);
        var storageFailure = DownloadFailureClassifier.Classify(
            new IOException("disk write failed"), DownloadFailureStage.LocalStorage);

        Assert.Equal(DownloadFailureCategory.Transient, networkFailure.Category);
        Assert.Equal(DownloadFailureCategory.LocalIo, storageFailure.Category);
    }

    [Fact]
    public void Does_not_retry_invalid_media()
    {
        var failure = DownloadFailureClassifier.Classify(new InvalidDataException("invalid image"));
        Assert.Equal(DownloadFailureCategory.Rejected, failure.Category);
        Assert.False(failure.IsRetryable);
    }
}
