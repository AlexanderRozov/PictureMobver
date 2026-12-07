using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Application.Results;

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

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            _download(++Calls, cancellationToken);
    }
