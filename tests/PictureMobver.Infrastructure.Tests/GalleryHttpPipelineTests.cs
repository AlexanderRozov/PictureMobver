using System.Net;
using System.Net.Http.Headers;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryHttpPipelineTests
{
    private static readonly Uri MediaUri = new("https://example.test/media/image.jpg");

    [Fact]
    public async Task Streams_a_large_response_without_provider_side_buffering()
    {
        var payload = new byte[12 * 1024 * 1024];
        new Random(17).NextBytes(payload);
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(HttpStatusCode.OK,
                new StreamContent(new MemoryStream(payload)), "image/jpeg"))));
        using var provider = new TestGalleryProvider(client);

        await using var response = await provider.OpenDownloadAsync(MediaUri, 0, null, null, CancellationToken.None);
        var received = 0L;
        var buffer = new byte[128 * 1024];
        int read;
        while ((read = await response.Content.ReadAsync(buffer)) > 0) received += read;

        Assert.Equal(payload.Length, received);
    }

    [Fact]
    public async Task Propagates_an_interrupted_body_stream()
    {
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
        {
            var content = new StreamContent(new FaultAfterBytesStream(8));
            content.Headers.ContentLength = 64;
            content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }));
        using var provider = new TestGalleryProvider(client);

        await using var response = await provider.OpenDownloadAsync(MediaUri, 0, null, null, CancellationToken.None);
        var buffer = new byte[32];
        Assert.Equal(8, await response.Content.ReadAsync(buffer));
        await Assert.ThrowsAsync<IOException>(async () => await response.Content.ReadAsync(buffer));
    }

    [Fact]
    public async Task Supports_slow_streaming_responses()
    {
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(HttpStatusCode.OK,
                new StreamContent(new DelayedReadStream([1, 2, 3], TimeSpan.FromMilliseconds(5))),
                "image/jpeg"))));
        using var provider = new TestGalleryProvider(client);

        await using var response = await provider.OpenDownloadAsync(MediaUri, 0, null, null, CancellationToken.None);
        var buffer = new byte[8];
        var read = await response.Content.ReadAsync(buffer);
        Assert.Equal(3, read);
        Assert.Equal(new byte[] { 1, 2, 3 }, buffer[..read]);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(509)]
    public async Task Preserves_missing_and_provider_throttle_status_codes(int statusCode)
    {
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse((HttpStatusCode)statusCode, new ByteArrayContent([]), "text/plain"))));
        using var provider = new TestGalleryProvider(client);

        await using var response = await provider.OpenDownloadAsync(MediaUri, 0, null, null, CancellationToken.None);
        Assert.Equal(statusCode, response.StatusCode);
    }

    [Fact]
    public async Task Exposes_retry_after_for_rate_limited_responses()
    {
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
        {
            var response = CreateResponse(HttpStatusCode.TooManyRequests, new ByteArrayContent([]), "text/plain");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(17));
            return Task.FromResult(response);
        }));
        using var provider = new TestGalleryProvider(client);

        await using var media = await provider.OpenDownloadAsync(MediaUri, 0, null, null, CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(17), media.RetryAfterDelay);
        Assert.Null(media.RetryAfterDate);
    }

    [Fact]
    public async Task Exposes_retry_after_http_date()
    {
        var retryAt = DateTimeOffset.UtcNow.AddMinutes(2);
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
        {
            var response = CreateResponse(HttpStatusCode.TooManyRequests,
                new ByteArrayContent([]), "text/plain");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAt);
            return Task.FromResult(response);
        }));
        using var provider = new TestGalleryProvider(client);

        await using var media = await provider.OpenDownloadAsync(
            MediaUri, 0, null, null, CancellationToken.None);

        Assert.Equal(retryAt, media.RetryAfterDate);
        Assert.Null(media.RetryAfterDelay);
    }

    [Fact]
    public async Task Exposes_server_ignored_range_as_a_full_response()
    {
        using var client = new HttpClient(new StubHttpMessageHandler((request, _) =>
        {
            Assert.Equal(128L, request.Headers.Range?.Ranges.Single().From);
            return Task.FromResult(CreateResponse(HttpStatusCode.OK, new ByteArrayContent([1, 2, 3]), "image/jpeg"));
        }));
        using var provider = new TestGalleryProvider(client);

        await using var response = await provider.OpenDownloadAsync(MediaUri, 128, "\"etag\"", null, CancellationToken.None);
        Assert.Equal((int)HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.RangeStart);
    }

    [Fact]
    public async Task Rejects_successful_html_challenge_pages()
    {
        using var client = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateResponse(HttpStatusCode.OK,
                new StringContent("<html>challenge</html>", System.Text.Encoding.UTF8, "text/html")))));
        using var provider = new TestGalleryProvider(client);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            provider.OpenDownloadAsync(MediaUri, 0, null, null, CancellationToken.None));
    }

    private static HttpResponseMessage CreateResponse(HttpStatusCode status, HttpContent content, string? mediaType = null)
    {
        if (mediaType is not null) content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(status) { Content = content };
    }

    private sealed class TestGalleryProvider(HttpClient client)
        : BooruGalleryProviderBase("test", "Test", "https://example.test", client)
    {
        public override Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GallerySearchPage([], request.Page, false));

        public override Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class FaultAfterBytesStream(int allowedBytes) : Stream
    {
        private int _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => allowedBytes;
        public override long Position { get => _sent; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent >= allowedBytes) throw new IOException("Simulated connection interruption.");
            var count = Math.Min(buffer.Length, allowedBytes - _sent);
            buffer.Span[..count].Fill(0x5A);
            _sent += count;
            return ValueTask.FromResult(count);
        }
    }

    private sealed class DelayedReadStream(byte[] bytes, TimeSpan delay) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => bytes.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(delay, cancellationToken);
            if (_position >= bytes.Length) return 0;
            var count = Math.Min(buffer.Length, bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }
}
