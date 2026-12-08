using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Net;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class GalleryBrowserTemporaryNotFoundProvider(int temporaryFailures) : IGallerySourceProvider
    {
        public string SourceId => "gelbooru";
        public string DisplayName => "Temporary 404 Gelbooru";
        public int Attempts { get; private set; }

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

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

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Attempts++;
            if (Attempts <= temporaryFailures)
                throw new HttpRequestException("Temporary CDN miss", null, HttpStatusCode.NotFound);

            Directory.CreateDirectory(destinationDirectory);
            var path = Path.Combine(destinationDirectory, $"gelbooru_{post.Id}.jpg");
            File.WriteAllBytes(path, [1, 2, 3]);
            return Task.FromResult(path);
        }
    }
