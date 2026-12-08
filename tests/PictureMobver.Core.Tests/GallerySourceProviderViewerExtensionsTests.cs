using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Core.Tests;

public sealed class GallerySourceProviderViewerExtensionsTests
{
    private static readonly GalleryPost Post = new(
        "test", 7, "https://example.test/preview.jpg", "https://example.test/original.jpg",
        [], null, null, null, null, ".jpg");

    [Fact]
    public async Task Viewer_count_comes_from_explicit_provider_contract()
    {
        IGallerySourceProvider provider = new IndexedTestProvider();
        var count = await provider.GetViewerMediaCountOrSingleAsync(Post);
        Assert.Equal(3, count);
    }

    [Fact]
    public async Task Viewer_open_preserves_requested_media_index()
    {
        IGallerySourceProvider provider = new IndexedTestProvider();
        await using var stream = await provider.OpenViewerMediaAsync(Post, 2);
        using var reader = new StreamReader(stream);
        Assert.Equal("media-2", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Single_image_provider_reports_one_and_rejects_other_indexes()
    {
        IGallerySourceProvider provider = new LegacyTestProvider();
        Assert.Equal(1, await provider.GetViewerMediaCountOrSingleAsync(Post));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => provider.OpenViewerMediaAsync(Post, 1));
    }

    private sealed class IndexedTestProvider : TestProviderBase
    {
        public override Task<int?> GetViewerMediaCountAsync(
            GalleryPost post, CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(3);

        public override Task<Stream> OpenViewerReadAsync(
            GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
        {
            if ((uint)mediaIndex >= 3)
                throw new ArgumentOutOfRangeException(nameof(mediaIndex));
            Stream stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"media-{mediaIndex}"));
            return Task.FromResult(stream);
        }
    }

    private sealed class LegacyTestProvider : TestProviderBase { }

    private abstract class TestProviderBase : IGallerySourceProvider
    {
        public virtual Task<int?> GetViewerMediaCountAsync(
            GalleryPost post, CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(1);

        public virtual Task<Stream> OpenViewerReadAsync(
            GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default)
        {
            if (mediaIndex != 0)
                throw new ArgumentOutOfRangeException(nameof(mediaIndex));
            return OpenReadAsync(new Uri(post.FileUrl, UriKind.Absolute), cancellationToken);
        }

        public string SourceId => "test";
        public string DisplayName => "Test";
        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<string>> SuggestTagsAsync(
            string prefix, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(
            Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<string> DownloadAsync(
            GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
