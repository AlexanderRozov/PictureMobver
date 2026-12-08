using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class AdapterTestFakeProvider(Exception failure) : IGallerySourceProvider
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

        public Task<string> DownloadAsync(
            GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            Task.FromException<string>(failure);
    }
