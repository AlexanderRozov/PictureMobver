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

    [Fact]
    public async Task LoadAsync_ForTenThousandPosts_BoundsActiveWorkAndStopsOnCancellation()
    {
        const int concurrency = 3;
        var coordinator = new GalleryThumbnailCoordinator();
        var posts = Enumerable.Range(1, 10_000).Select(id => CreatePost(id)).ToArray();
        using var cancellation = new CancellationTokenSource();
        var workersStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var active = 0;
        var maximumActive = 0;

        var run = coordinator.LoadAsync<int>(
            posts,
            concurrency,
            async (_, token) =>
            {
                var current = Interlocked.Increment(ref active);
                while (true)
                {
                    var observed = Volatile.Read(ref maximumActive);
                    if (observed >= current ||
                        Interlocked.CompareExchange(ref maximumActive, current, observed) == observed)
                        break;
                }

                if (Interlocked.Increment(ref started) == concurrency)
                    workersStarted.TrySetResult();

                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    return 1;
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            },
            (_, _, _) => Task.CompletedTask,
            (_, _, _) => Task.CompletedTask,
            cancellation.Token);

        await workersStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(result.WasCancelled);
        Assert.Equal(0, result.Settled);
        Assert.Equal(concurrency, maximumActive);
        Assert.Equal(concurrency, started);
        Assert.Equal(0, active);
    }

    [Fact]
    public async Task LoadAsync_BoundsPresentationCallbacksToWorkerConcurrency()
    {
        const int concurrency = 4;
        var coordinator = new GalleryThumbnailCoordinator();
        var posts = Enumerable.Range(1, 10_000).Select(id => CreatePost(id)).ToArray();
        using var cancellation = new CancellationTokenSource();
        var callbacksStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var active = 0;
        var maximumActive = 0;

        var run = coordinator.LoadAsync<int>(
            posts,
            concurrency,
            (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(1);
            },
            async (_, _, token) =>
            {
                var current = Interlocked.Increment(ref active);
                while (true)
                {
                    var observed = Volatile.Read(ref maximumActive);
                    if (observed >= current ||
                        Interlocked.CompareExchange(ref maximumActive, current, observed) == observed)
                        break;
                }

                if (Interlocked.Increment(ref started) == concurrency)
                    callbacksStarted.TrySetResult();

                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            },
            (_, _, _) => Task.CompletedTask,
            cancellation.Token);

        await callbacksStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(result.WasCancelled);
        Assert.Equal(concurrency, maximumActive);
        Assert.Equal(concurrency, started);
        Assert.Equal(0, active);
    }

    private static GalleryPost CreatePost(long id) =>
        new("danbooru", id, "https://example.test/preview.jpg",
            $"https://example.test/{id}.jpg", [], 100, 100, 100, "safe", ".jpg");
}
