using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Sources;
using System.Net;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class GalleryBrowserNotFoundProvider : IGallerySourceProvider
    {
        public string SourceId => "gelbooru";
        public string DisplayName => "Fake Gelbooru";

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("Not found", null, HttpStatusCode.NotFound);

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            if (post.Id == 404)
                throw new HttpRequestException("Not found", null, HttpStatusCode.NotFound);

            Directory.CreateDirectory(destinationDirectory);
            var path = Path.Combine(destinationDirectory, $"gelbooru_{post.Id}.jpg");
            File.WriteAllBytes(path, [1, 2, 3]);
            return Task.FromResult(path);
        }
    }
