using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using PictureMobver.Infrastructure.Sources.EHentai;
using PictureMobver.Infrastructure.Sources.Yandere;
using PictureMobver.Infrastructure.Sources.Gelboru;
using PictureMobver.Infrastructure.Sources.Rule34;

using System.Net;
using System.Text;
using PictureMobver.Infrastructure.Sources.E621;
using PictureMobver.Infrastructure.Sources.Danboru;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryDownloadQueuePersistenceTests
{
    [Fact]
    public async Task DownloadQueue_CanRemoveSelectedAndClearPendingItems()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.json"));
            var posts = new[]
            {
                new GalleryPost("danbooru", 1, "https://example.test/1.jpg", "https://example.test/1.jpg", [], 10, 10, 10, "s", ".jpg"),
                new GalleryPost("danbooru", 2, "https://example.test/2.jpg", "https://example.test/2.jpg", [], 10, 10, 10, "s", ".jpg")
            };
            Assert.Equal(2, await queue.EnqueueAsync(posts, directory));
            Assert.Equal(1, await queue.RemoveAsync([("danbooru", 1L)]));
            Assert.Equal(2, Assert.Single(queue.Items).PostId);
            Assert.Equal(1, await queue.ClearAsync());
            Assert.Empty(queue.Items);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_MigratesLegacyJsonQueueToSqlite()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var legacyPath = Path.Combine(directory, "queue.json");
        var post = new GalleryPost("danbooru", 789, "https://example.test/p.jpg",
            "https://example.test/f.jpg", ["migration"], 100, 100, 2048, "s", ".jpg");
        var item = new GalleryDownloadQueueItem("danbooru", 789, post, directory,
            GalleryDownloadStatus.Pending, null, null, DateTimeOffset.UtcNow);

        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(legacyPath, System.Text.Json.JsonSerializer.Serialize(
                new[] { item }, new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
                }));

            var queue = new GalleryDownloadQueue(legacyPath);
            await queue.LoadAsync();

            var restored = Assert.Single(queue.Items);
            Assert.Equal(789, restored.PostId);
            Assert.Equal("migration", Assert.Single(restored.Post.Tags));
            Assert.True(File.Exists(legacyPath + ".migrated"));
            Assert.True(File.Exists(legacyPath + ".db"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_PersistsContentHashIndexAcrossRestarts()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var queuePath = Path.Combine(directory, "queue.json");
        var destination = Path.Combine(directory, "downloads");
        var firstPost = new GalleryPost("danbooru", 901, "https://example.test/901.jpg",
            "https://example.test/901.jpg", [], 10, 10, 3, "s", ".jpg");
        var secondPost = new GalleryPost("danbooru", 902, "https://example.test/902.jpg",
            "https://example.test/902.jpg", [], 10, 10, 3, "s", ".jpg");

        try
        {
            var firstQueue = new GalleryDownloadQueue(queuePath);
            await firstQueue.EnqueueAsync([firstPost], destination);
            await firstQueue.ProcessPendingAsync(new GalleryBrowserFakeProvider());
            var firstPath = Assert.Single(firstQueue.Items).DownloadedPath!;
            Assert.True(File.Exists(firstPath));

            var restoredQueue = new GalleryDownloadQueue(queuePath);
            await restoredQueue.LoadAsync();
            await restoredQueue.EnqueueAsync([secondPost], destination);
            await restoredQueue.ProcessPendingAsync(new GalleryBrowserFakeProvider());

            var secondItem = Assert.Single(restoredQueue.Items, x => x.PostId == secondPost.Id);
            var secondPath = Path.Combine(destination, "danbooru_902.jpg");
            Assert.Equal(secondPath, secondItem.DownloadedPath);
            Assert.True(File.Exists(secondPath));
            Assert.Contains($"Duplicate content of {Path.GetFileName(firstPath)}", secondItem.Error);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_RetriesTransientServerErrorsBeforeCompleting()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.json"));
            var post = new GalleryPost("gelbooru", 503, "https://example.test/preview.jpg",
                "https://example.test/image.jpg", [], 10, 10, 10, "s", ".jpg");
            var provider = new GalleryBrowserTransientProvider();
            await queue.EnqueueAsync([post], directory);

            await queue.ProcessPendingAsync(provider);

            Assert.Equal(3, provider.Attempts);
            Assert.Equal(GalleryDownloadStatus.Completed, Assert.Single(queue.Items).Status);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_DoesNotRetryPermanent404()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.json"));
            var post = new GalleryPost("gelbooru", 504, "https://example.test/preview.jpg",
                "https://example.test/recovering.jpg", [], 10, 10, 10, "s", ".jpg");
            var provider = new GalleryBrowserTemporaryNotFoundProvider(temporaryFailures: 2);
            await queue.EnqueueAsync([post], directory);

            await queue.ProcessPendingAsync(provider);

            Assert.Equal(1, provider.Attempts);
            Assert.Equal(GalleryDownloadStatus.Unavailable, Assert.Single(queue.Items).Status);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_MarksHttp404AsUnavailableInsteadOfRetryableFailure()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new GalleryDownloadQueue(Path.Combine(directory, "queue.json"));
            var missingPost = new GalleryPost("gelbooru", 404, "https://example.test/preview.jpg",
                "https://example.test/missing.jpg", [], 10, 10, 10, "s", ".jpg");
            var availablePost = new GalleryPost("gelbooru", 405, "https://example.test/preview.jpg",
                "https://example.test/available.jpg", [], 10, 10, 10, "s", ".jpg");
            await queue.EnqueueAsync([missingPost, availablePost], directory);

            await queue.ProcessPendingAsync(new GalleryBrowserNotFoundProvider());

            var items = queue.Items.ToDictionary(item => item.PostId);
            Assert.Equal(GalleryDownloadStatus.Unavailable, items[404].Status);
            Assert.Contains("HTTP 404", items[404].Error);
            Assert.Contains("missing.jpg", items[404].Error);
            Assert.Equal(GalleryDownloadStatus.Completed, items[405].Status);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_PersistsAndRestoresPendingPosts()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "queue.json");
        var post = new GalleryPost("danbooru", 123, "https://example.test/p.jpg",
            "https://example.test/f.jpg", ["tag"], 100, 100, 2048, "s", ".jpg");

        try
        {
            var first = new GalleryDownloadQueue(path);
            Assert.Equal(1, await first.EnqueueAsync([post], directory));

            var restored = new GalleryDownloadQueue(path);
            await restored.LoadAsync();

            var item = Assert.Single(restored.Items);
            Assert.Equal(123, item.PostId);
            Assert.Equal(GalleryDownloadStatus.Pending, item.Status);
            Assert.Equal(directory, item.DestinationDirectory);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueue_SkipsQueuedDuplicates_AndRequeuesCompletedFilesThatWentMissing()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var queuePath = Path.Combine(directory, "queue.json");
        var destination = Path.Combine(directory, "downloads");
        var post = new GalleryPost("danbooru", 456, "https://example.test/p.jpg",
            "https://example.test/f.jpg", ["tag"], 100, 100, 2048, "s", ".jpg");

        try
        {
            var queue = new GalleryDownloadQueue(queuePath);
            Assert.Equal(1, await queue.EnqueueAsync([post], destination));
            Assert.Equal(0, await queue.EnqueueAsync([post], destination));

            var provider = new GalleryBrowserFakeProvider();
            await queue.ProcessPendingAsync(provider);
            Assert.Equal(GalleryDownloadStatus.Completed, Assert.Single(queue.Items).Status);
            Assert.Equal(1, provider.DownloadCount);

            File.Delete(Assert.Single(queue.Items).DownloadedPath!);
            var restored = new GalleryDownloadQueue(queuePath);
            await restored.LoadAsync();

            Assert.Equal(GalleryDownloadStatus.Pending, Assert.Single(restored.Items).Status);
            Assert.Equal(0, await restored.EnqueueAsync([post], destination));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
