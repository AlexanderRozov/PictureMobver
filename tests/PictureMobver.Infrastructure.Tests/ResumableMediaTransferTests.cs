using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Net;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

public sealed class ResumableMediaTransferTests
{
    [Fact]
    public async Task ResumesFromLastPersistedByteWhenRangeAndValidatorMatch()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-Resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var payload = Encoding.UTF8.GetBytes("0123456789abcdef");
            using var cancellation = new CancellationTokenSource();
            var provider = new FakeResumableProvider(payload, cancellation);
            var service = new ResumableMediaTransferService();
            var post = new GalleryPost("fake", 42, "https://example.test/preview.jpg",
                "https://example.test/file.bin", [], 16, 1, payload.Length, "s", ".bin");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.DownloadAsync(provider, post, directory, null, cancellation.Token));

            var finalPath = await service.DownloadAsync(provider, post, directory, null, CancellationToken.None);

            Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
            Assert.Equal(new long[] { 0, 4 }, provider.RequestOffsets);
            Assert.False(File.Exists(finalPath + ".part"));
            Assert.False(File.Exists(finalPath + ".part.json"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestartsFromZeroWhenServerIgnoresRangeInsteadOfAppendingFullBody()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-RangeFallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var payload = Encoding.UTF8.GetBytes("0123456789abcdef");
            using var cancellation = new CancellationTokenSource();
            var provider = new FakeResumableProvider(payload, cancellation, ignoreRange: true);
            var service = new ResumableMediaTransferService();
            var post = new GalleryPost("fake", 43, "https://example.test/preview.jpg",
                "https://example.test/file.bin", [], 16, 1, payload.Length, "s", ".bin");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.DownloadAsync(provider, post, directory, null, cancellation.Token));

            var finalPath = await service.DownloadAsync(provider, post, directory, null, CancellationToken.None);

            Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));
            Assert.Equal(new long[] { 0, 4 }, provider.RequestOffsets);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FakeResumableProvider(byte[] payload, CancellationTokenSource cancellation, bool ignoreRange = false)
        : IResumableGalleryDownloadProvider
    {
        private int _requestCount;
        public List<long> RequestOffsets { get; } = [];
        public string SourceId => "fake";
        public string DisplayName => "Fake";
        public bool SupportsResumableTransfer => true;
        public string GetDownloadFileName(GalleryPost post) => $"fake_{post.Id}.bin";

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GallerySearchPage([], request.Page, false));

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream(payload, writable: false));

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> DownloadResumableAsync(
            GalleryPost post, string destinationDirectory, IProgress<GalleryDownloadProgress>? progress,
            CancellationToken cancellationToken = default) =>
            new ResumableMediaTransferService().DownloadAsync(this, post, destinationDirectory, progress, cancellationToken);

        public Task<GalleryMediaResponse> OpenDownloadAsync(
            Uri mediaUri, long offset, string? entityTag, DateTimeOffset? lastModified,
            CancellationToken cancellationToken = default)
        {
            RequestOffsets.Add(offset);
            var request = Interlocked.Increment(ref _requestCount);
            if (request == 1)
            {
                var stream = new CancelAfterFirstChunkStream(payload.AsMemory(0, 4), cancellation);
                return Task.FromResult(new GalleryMediaResponse(stream, (int)HttpStatusCode.OK,
                    payload.Length, null, null, "\"test-etag\"", null,
                    () => { stream.Dispose(); return ValueTask.CompletedTask; }));
            }

            Assert.Equal(4L, offset);
            Assert.Equal("\"test-etag\"", entityTag);
            if (ignoreRange)
            {
                var fullResponse = new MemoryStream(payload, writable: false);
                return Task.FromResult(new GalleryMediaResponse(fullResponse, (int)HttpStatusCode.OK,
                    payload.Length, null, null, "\"test-etag\"", null,
                    () => { fullResponse.Dispose(); return ValueTask.CompletedTask; }));
            }
            var remainder = new MemoryStream(payload, 4, payload.Length - 4, writable: false);
            return Task.FromResult(new GalleryMediaResponse(remainder, (int)HttpStatusCode.PartialContent,
                payload.Length - 4, 4, payload.Length, "\"test-etag\"", null,
                () => { remainder.Dispose(); return ValueTask.CompletedTask; }));
        }
    }

    private sealed class CancelAfterFirstChunkStream(ReadOnlyMemory<byte> firstChunk, CancellationTokenSource cancellation)
        : Stream
    {
        private bool _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => firstChunk.Length;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sent)
            {
                _sent = true;
                var count = Math.Min(buffer.Length, firstChunk.Length);
                firstChunk[..count].CopyTo(buffer);
                return ValueTask.FromResult(count);
            }

            cancellation.Cancel();
            return ValueTask.FromCanceled<int>(cancellationToken);
        }
    }
}
