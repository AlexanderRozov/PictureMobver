using System.Net;
using PictureMobver.Application.Gallery;
using PictureMobver.Application.Results;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;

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

        public Task<string> DownloadAsync(
            GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            Task.FromException<string>(failure);
    }
