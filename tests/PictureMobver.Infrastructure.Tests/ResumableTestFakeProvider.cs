using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Net;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class ResumableTestFakeProvider(byte[] payload, CancellationTokenSource cancellation, bool ignoreRange = false)
        : IGallerySourceProvider
    {
        private int _requestCount;
        public List<long> RequestOffsets { get; } = [];
        public string SourceId => "fake";
        public string DisplayName => "Fake";
        public ProviderCapabilities Capabilities => ProviderCapabilities.Legacy with { SupportsResumableDownloads = true };
        public string GetDownloadFileName(GalleryPost post) => $"fake_{post.Id}.bin";

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GallerySearchPage([], request.Page, false));

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream(payload, writable: false));

        public Task<int?> GetViewerMediaCountAsync(
            GalleryPost post, CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(1);

        public Task<Stream> OpenViewerReadAsync(
            GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
        {
            if (mediaIndex != 0)
                throw new ArgumentOutOfRangeException(nameof(mediaIndex));
            return OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
        }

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
                var stream = new ResumableTestCancelAfterFirstChunkStream(payload.AsMemory(0, 4), cancellation);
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
