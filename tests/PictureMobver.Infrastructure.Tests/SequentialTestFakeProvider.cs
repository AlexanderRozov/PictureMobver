using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal class SequentialTestFakeProvider : IGallerySourceProvider
    {
        private readonly Func<int, CancellationToken, Task<string>> _download;

        public SequentialTestFakeProvider(Func<int, Task<string>> download)
            : this((call, _) => download(call)) { }

        public SequentialTestFakeProvider(Func<int, CancellationToken, Task<string>> download) => _download = download;

        public int Calls { get; protected set; }
        public string SourceId => "fake";
        public string DisplayName => "Fake";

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

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            _download(++Calls, cancellationToken);
    }
