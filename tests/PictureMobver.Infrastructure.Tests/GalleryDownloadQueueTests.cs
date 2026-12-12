using System.Net;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryDownloadQueueTests
{
    private static readonly byte[] PngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x01, 0x02, 0x03, 0x04
    ];

    [Fact]
    public async Task Enqueue_result_returns_typed_storage_error_when_database_cannot_be_opened()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "queue.db");
            Directory.CreateDirectory(databasePath);
            var queue = new GalleryDownloadQueue(databasePath);

            var result = await queue.EnqueueResultAsync([CreatePost(90)], directory);

            Assert.True(result.IsFailure);
            Assert.Equal("gallery_queue.load_storage", result.Error!.Code);
            Assert.Equal(PictureMobver.Application.Results.ErrorKind.Storage, result.Error.Kind);
            Assert.Empty(queue.Items);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Load_result_returns_storage_error_when_database_path_is_not_a_file()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "queue.db");
            Directory.CreateDirectory(databasePath);
            var queue = new GalleryDownloadQueue(databasePath);
            var result = await queue.LoadResultAsync();
            Assert.True(result.IsFailure);
            Assert.Equal("gallery_queue.load_storage", result.Error!.Code);
            Assert.Equal(PictureMobver.Application.Results.ErrorKind.Storage, result.Error.Kind);
            Assert.Empty(queue.Items);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Enqueue_does_not_change_memory_when_queue_persistence_fails()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var persistence = new FailingGalleryDownloadQueuePersistence(failMutations: true);
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.db"), persistence);
            await queue.LoadAsync();

            var result = await queue.EnqueueResultAsync([CreatePost(89)], directory);

            Assert.True(result.IsFailure);
            Assert.Equal("test.queue.mutation", result.Error!.Code);
            Assert.Empty(queue.Items);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Queue_mutation_result_methods_preserve_original_persistence_errors()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var persistence = new FailingGalleryDownloadQueuePersistence(failMutations: true);
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.db"), persistence);
            await queue.LoadAsync();

            var orderResult = await queue.SetOrderResultAsync(GalleryDownloadOrder.NewestFirst);
            var removeResult = await queue.RemoveResultAsync([("fake", 1L)]);
            var clearResult = await queue.ClearResultAsync();

            Assert.True(orderResult.IsFailure);
            Assert.True(removeResult.IsFailure);
            Assert.True(clearResult.IsFailure);
            Assert.Equal("test.queue.mutation", orderResult.Error!.Code);
            Assert.Equal("test.queue.mutation", removeResult.Error!.Code);
            Assert.Equal("test.queue.mutation", clearResult.Error!.Code);
            Assert.Equal(GalleryDownloadOrder.OldestFirst, queue.QueueOrder);
            Assert.Empty(queue.Items);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Queue_does_not_start_provider_download_when_initial_state_cannot_be_persisted()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var provider = new QueueTestFakeProvider(PngBytes);
            var persistence = new FailingGalleryDownloadQueuePersistence();
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.db"), persistence);

            await queue.LoadAsync();
            Assert.Equal(1, await queue.EnqueueAsync([CreatePost(91)], directory));

            await queue.ProcessPendingAsync(provider);

            Assert.Equal(0, provider.DownloadCalls);
            Assert.Equal(1, queue.GetStatusCounts("fake").Pending);
            Assert.Contains(queue.Items, item =>
                item.PostId == 91 &&
                item.Error is not null &&
                item.Error.Contains("Simulated queue database write failure", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Hash_storage_failure_keeps_downloaded_file_completed_without_retry()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var provider = new QueueTestFakeProvider(PngBytes);
            var queue = new GalleryDownloadQueue(
                Path.Combine(directory, "queue.db"),
                fileHashService: new FailingGalleryFileHashService());

            await queue.LoadAsync();
            Assert.Equal(1, await queue.EnqueueAsync([CreatePost(92)], directory));
            await queue.ProcessPendingAsync(provider);

            var item = Assert.Single(queue.Items, item => item.PostId == 92);
            Assert.Equal(GalleryDownloadStatus.Completed, item.Status);
            Assert.Contains("integrity check failed", item.Error!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, provider.DownloadCalls);
            Assert.True(File.Exists(Path.Combine(directory, "fake_92.png")));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Local_provider_storage_error_is_not_retried()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var provider = new QueueTestFakeProvider(
                PngBytes, downloadException: new UnauthorizedAccessException("Destination is not writable."));
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.db"));

            await queue.LoadAsync();
            Assert.Equal(1, await queue.EnqueueAsync([CreatePost(93)], directory));
            await queue.ProcessPendingAsync(provider);

            Assert.Equal(1, provider.DownloadCalls);
            Assert.Equal(1, queue.GetStatusCounts("fake").Failed);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Inaccessible_existing_file_is_reported_and_not_downloaded_again()
    {
        var directory = CreateTemporaryDirectory();
        FileStream? lockStream = null;
        try
        {
            var existingPath = Path.Combine(directory, "fake_94.png");
            await File.WriteAllBytesAsync(existingPath, PngBytes);
            lockStream = new FileStream(existingPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            var provider = new QueueTestFakeProvider(PngBytes);
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.db"));
            await queue.LoadAsync();
            Assert.Equal(1, await queue.EnqueueAsync([CreatePost(94)], directory));

            await queue.ProcessPendingAsync(provider);

            Assert.Equal(0, provider.DownloadCalls);
            Assert.Equal(1, queue.GetStatusCounts("fake").Failed);
            Assert.Contains(queue.Items, item =>
                item.PostId == 94 &&
                item.Error is not null);
        }
        finally
        {
            lockStream?.Dispose();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Existing_sample_does_not_satisfy_an_original_download()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var samplePath = Path.Combine(directory, "fake_1_sample.png");
            await File.WriteAllBytesAsync(samplePath, PngBytes);
            var provider = new QueueTestFakeProvider(PngBytes);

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
            var provider = new QueueTestFakeProvider(PngBytes, HttpStatusCode.NotFound);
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
            var provider = new QueueTestFakeProvider(PngBytes);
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

    
}
