using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using System.Net;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class SearchUseCaseRetryTestProvider : IGallerySourceProvider
    {
        public int Calls { get; private set; }
        public string SourceId => "retry-test";
        public string DisplayName => "Retry test";

        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            if (Calls == 1)
                throw new GalleryHttpException(
                    "Temporary rate limit",
                    HttpStatusCode.TooManyRequests,
                    retryAfterDelay: TimeSpan.Zero);

            return Task.FromResult(new GallerySearchPage(
                [new GalleryPost(SourceId, 1, "https://example.test/preview.jpg",
                    "https://example.test/original.jpg", [], 100, 100, 1024, "s", ".jpg")],
                1,
                false));
        }

        public Task<IReadOnlyList<string>> SuggestTagsAsync(
            string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(Stream.Null);

        public Task<string> DownloadAsync(
            GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }
