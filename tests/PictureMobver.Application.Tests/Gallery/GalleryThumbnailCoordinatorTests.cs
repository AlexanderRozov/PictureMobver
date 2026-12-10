using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GalleryThumbnailCoordinatorTests
{
    [Fact]
    public async Task LoadAsync_RetriesFailedItemsAndPublishesSuccessfulResult()
    {
        var coordinator = new GalleryThumbnailCoordinator();
        var post = CreatePost(1);
        var attempts = 0;
        var loaded = new List<long>();
        var failed = new List<long>();

        var result = await coordinator.LoadAsync<byte[]>(
            [post],
            concurrency: 1,
            async (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (Interlocked.Increment(ref attempts) < 3)
                    throw new IOException("temporary thumbnail read failure");
                await Task.Yield();
                return new byte[] { 1, 2, 3 };
            },
            (item, _, _) =>
            {
                loaded.Add(item.Id);
                return Task.CompletedTask;
            },
            (item, _, _) =>
            {
                failed.Add(item.Id);
                return Task.CompletedTask;
            });

        Assert.Equal(3, attempts);
        Assert.Equal(new[] { post.Id }, loaded);
        Assert.Empty(failed);
        Assert.Equal(new GalleryThumbnailBatchResult(1, 0, 1, false), result);
    }

    [Fact]
    public async Task LoadAsync_ReportsFailureAfterMaximumAttempts()
    {
        var coordinator = new GalleryThumbnailCoordinator();
        var post = CreatePost(2);
        var attempts = 0;
        var failed = new List<long>();

        var result = await coordinator.LoadAsync<byte[]>(
            [post],
            concurrency: 1,
            (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref attempts);
                throw new InvalidDataException("invalid thumbnail payload");
            },
            (_, _, _) => Task.CompletedTask,
            (item, _, _) =>
            {
                failed.Add(item.Id);
                return Task.CompletedTask;
            });

        Assert.Equal(3, attempts);
        Assert.Equal(new[] { post.Id }, failed);
        Assert.Equal(new GalleryThumbnailBatchResult(0, 1, 1, false), result);
    }

    private static GalleryPost CreatePost(long id) =>
        new("danbooru", id, "https://example.test/preview.jpg",
            $"https://example.test/{id}.jpg", [], 100, 100, 100, "safe", ".jpg");
}
