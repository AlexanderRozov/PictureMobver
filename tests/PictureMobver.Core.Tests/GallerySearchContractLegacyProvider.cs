using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class GallerySearchContractLegacyProvider : IGallerySourceProvider
    {
        public string SourceId => "legacy-test";
        public string DisplayName => "Legacy test";
        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GallerySearchPage(Array.Empty<GalleryPost>(), 1, false));
        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(Stream.Null);
        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }
