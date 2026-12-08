using System.Net;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class QueueTestFakeProvider(
    byte[] bytes,
    HttpStatusCode? failureStatusCode = null,
    Exception? downloadException = null) : IGallerySourceProvider
    {
        private int _downloadCalls;
        public int DownloadCalls => Volatile.Read(ref _downloadCalls);
        public string SourceId => "fake";
        public string DisplayName => "Fake";

        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GallerySearchPage([], request.Page, false));

        public Task<IReadOnlyList<string>> SuggestTagsAsync(
            string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));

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

        public async Task<string> DownloadAsync(
            GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _downloadCalls);
            if (downloadException is not null)
                throw downloadException;
            if (failureStatusCode.HasValue)
                throw new HttpRequestException("Remote media not found.", null, failureStatusCode.Value);
            Directory.CreateDirectory(destinationDirectory);
            var path = Path.Combine(destinationDirectory, $"fake_{post.Id}.png");
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            return path;
        }
    }
