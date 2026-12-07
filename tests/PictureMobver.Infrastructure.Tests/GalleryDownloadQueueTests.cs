using System.Net;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryDownloadQueueTests
{
    private static readonly byte[] PngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x01, 0x02, 0x03, 0x04
    ];

    [Fact]
    public async Task Existing_sample_does_not_satisfy_an_original_download()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var samplePath = Path.Combine(directory, "fake_1_sample.png");
            await File.WriteAllBytesAsync(samplePath, PngBytes);
            var provider = new FakeProvider(PngBytes);

            GalleryDownloadQueue galleryDownloadQueue = new(Path.Combine(directory, "queue.db"));
            
            var post = CreatePost(1);

            await galleryDownloadQueue.LoadAsync();
            Assert.Equal(1, await galleryDownloadQueue.EnqueueAsync([post], directory));
            await galleryDownloadQueue.ProcessPendingAsync(provider);

            Assert.Equal(1, provider.DownloadCalls);
            Assert.True(File.Exists(samplePath));
            Assert.True(File.Exists(Path.Combine(directory, "fake_1.png")));
            Assert.Equal(1, galleryDownloadQueue.GetStatusCounts("fake").Completed);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Missing_media_is_returned_as_typed_failure_and_marked_unavailable_without_retry()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var provider = new FakeProvider(PngBytes, HttpStatusCode.NotFound);
            GalleryDownloadQueue queue = new(Path.Combine(directory, "queue.db"));
            await queue.LoadAsync();
            Assert.Equal(1, await queue.EnqueueAsync([CreatePost(77)], directory));

            await queue.ProcessPendingAsync(provider);

            Assert.Equal(1, provider.DownloadCalls);
            Assert.Equal(1, queue.GetStatusCounts("fake").Unavailable);
            Assert.Contains(queue.Items, item =>
                item.PostId == 77 &&
                item.Error is not null &&
                item.Error.Contains("https://example.test/77.png", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Duplicate_content_is_recorded_without_deleting_either_download()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var provider = new FakeProvider(PngBytes);
            GalleryDownloadQueue queue = new(Path.Combine(directory, "queue.db"));
            var posts = new[] { CreatePost(10), CreatePost(11) };

            await queue.LoadAsync();
            Assert.Equal(2, await queue.EnqueueAsync(posts, directory));
            await queue.ProcessPendingAsync(provider);

            var firstPath = Path.Combine(directory, "fake_10.png");
            var secondPath = Path.Combine(directory, "fake_11.png");
            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));
            Assert.Equal(PngBytes, await File.ReadAllBytesAsync(firstPath));
            Assert.Equal(PngBytes, await File.ReadAllBytesAsync(secondPath));
            Assert.Equal(2, queue.GetStatusCounts("fake").Completed);
            Assert.Contains(queue.Items, item =>
                item.Error is not null && item.Error.Contains("both files were retained", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static GalleryPost CreatePost(long id) =>
        new("fake", id, $"https://example.test/{id}_preview.png",
            $"https://example.test/{id}.png", [], 2, 2, PngBytes.Length, null, ".png");

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PictureMobver-Queue-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeProvider(byte[] bytes, HttpStatusCode? failureStatusCode = null) : IGallerySourceProvider
    {
        private int _downloadCalls;
        public int DownloadCalls => Volatile.Read(ref _downloadCalls);
        public string SourceId => "fake";
        public string DisplayName => "Fake";

        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GallerySearchPage([], request.Page, false));

        public Task<IReadOnlyList<string>> SuggestTagsAsync(
            string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));

        public async Task<string> DownloadAsync(
            GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _downloadCalls);
            if (failureStatusCode.HasValue)
                throw new HttpRequestException("Remote media not found.", null, failureStatusCode.Value);
            Directory.CreateDirectory(destinationDirectory);
            var path = Path.Combine(destinationDirectory, $"fake_{post.Id}.png");
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            return path;
        }
    }
}
