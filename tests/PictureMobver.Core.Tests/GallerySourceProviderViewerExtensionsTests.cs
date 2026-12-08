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
    public async Task Provider_without_explicit_viewer_contract_is_rejected()
    {
        IGallerySourceProvider provider = new LegacyTestProvider();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.GetViewerMediaCountOrSingleAsync(Post));
        Assert.Contains(nameof(IViewerMediaProvider), error.Message);
    }

    private sealed class IndexedTestProvider : TestProviderBase, IViewerMediaProvider
    {
        public Task<int?> GetViewerMediaCountAsync(
            GalleryPost post, CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(3);

        public Task<Stream> OpenViewerReadAsync(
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
