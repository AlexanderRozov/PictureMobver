using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using PictureMobver.Infrastructure.Sources;
using System.Net;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class GalleryBrowserTransientProvider : IGallerySourceProvider
    {
        public string SourceId => "gelbooru";
        public string DisplayName => "Transient Gelbooru";
        public int Attempts { get; private set; }

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Attempts++;
            if (Attempts < 3)
                throw new HttpRequestException("Temporary server error", null, HttpStatusCode.ServiceUnavailable);

            Directory.CreateDirectory(destinationDirectory);
            var path = Path.Combine(destinationDirectory, $"gelbooru_{post.Id}.jpg");
            File.WriteAllBytes(path, [1, 2, 3]);
            return Task.FromResult(path);
        }
    }
