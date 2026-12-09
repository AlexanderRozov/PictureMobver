using PictureMobver.App;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using Xunit;

namespace PictureMobver.App.Tests;

public sealed class GalleryViewerSequentialSessionTests
{
    [Fact]
    public async Task PauseWaitsAtMediaBoundaryAndResumeContinuesFromNextMedia()
    {
        var provider = new StubGalleryProvider(mediaCount: 2);
        var firstMediaStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstMedia = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondMediaStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processed = new List<int>();
        var post = CreatePost();

        var session = new GalleryViewerSequentialSession(
            [post],
            new GallerySourceProviderRegistry([provider]),
            outcomeJournal: null,
            processMediaAsync: async (_, _, mediaIndex, cancellationToken) =>
            {
                processed.Add(mediaIndex);
                if (mediaIndex == 0)
                {
                    firstMediaStarted.TrySetResult();
                    await releaseFirstMedia.Task.WaitAsync(cancellationToken);
                }
                else
                {
                    secondMediaStarted.TrySetResult();
                }

                return GalleryViewerSequentialMediaResult.Success(null, isSample: false);
            },
            positionChanged: (_, _, _) => { },
            statusChanged: _ => { });

        try
        {
            var completion = session.StartAsync(0);
            await firstMediaStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            session.Pause();
            releaseFirstMedia.TrySetResult();
            await Task.Yield();

            Assert.False(secondMediaStarted.Task.IsCompleted);
            Assert.Equal(new[] { 0 }, processed);

            session.Resume();
            await completion.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(new[] { 0, 1 }, processed);
            Assert.Equal(2, session.SavedCount);
            Assert.Equal(0, session.FailedCount);
            Assert.True(session.IsCompleted);
        }
        finally
        {
            await session.DisposeAsync();
        }
    }


    [Fact]
    public async Task PauseOnFinalMediaHoldsPostCursorUntilResume()
    {
        var provider = new StubGalleryProvider(mediaCount: 1);
        var firstPostMediaStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstPostMedia = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPostStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstPost = CreatePost();
        var secondPost = new GalleryPost(
            "test", 43, "https://example.test/preview-2.jpg", "https://example.test/original-2.jpg",
            [], 640, 480, 123, null, ".jpg");

        var session = new GalleryViewerSequentialSession(
            [firstPost, secondPost],
            new GallerySourceProviderRegistry([provider]),
            outcomeJournal: null,
            processMediaAsync: async (post, _, _, cancellationToken) =>
            {
                if (post.Id == firstPost.Id)
                {
                    firstPostMediaStarted.TrySetResult();
                    await releaseFirstPostMedia.Task.WaitAsync(cancellationToken);
                }
                else
                {
                    secondPostStarted.TrySetResult();
                }

                return GalleryViewerSequentialMediaResult.Success(null, isSample: false);
            },
            positionChanged: (_, _, _) => { },
            statusChanged: _ => { });

        try
        {
            var completion = session.StartAsync(0);
            await firstPostMediaStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            session.Pause();
            releaseFirstPostMedia.TrySetResult();
            await Task.Yield();

            Assert.False(secondPostStarted.Task.IsCompleted);

            session.Resume();
            await completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(secondPostStarted.Task.IsCompleted);
            Assert.Equal(2, session.SavedCount);
        }
        finally
        {
            await session.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopCancelsMediaEnumerationAndWaitsForWorkflowCompletion()
    {
        var provider = new BlockingGalleryProvider();
        var callbackInvoked = false;
        var session = new GalleryViewerSequentialSession(
            [CreatePost()],
            new GallerySourceProviderRegistry([provider]),
            outcomeJournal: null,
            processMediaAsync: (_, _, _, _) =>
            {
                callbackInvoked = true;
                return Task.FromResult(GalleryViewerSequentialMediaResult.Success(null, false));
            },
            positionChanged: (_, _, _) => { },
            statusChanged: _ => { });

        try
        {
            _ = session.StartAsync(0);
            await provider.EnumerationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            await session.StopAsync();

            Assert.True(session.IsStopped);
            Assert.False(callbackInvoked);
        }
        finally
        {
            await session.DisposeAsync();
        }
    }

    private static GalleryPost CreatePost() =>
        new("test", 42, "https://example.test/preview.jpg", "https://example.test/original.jpg",
            [], 640, 480, 123, null, ".jpg");

    private sealed class StubGalleryProvider(int mediaCount) : IGallerySourceProvider
    {
        public string SourceId => "test";
        public string DisplayName => "Test";

        public Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(mediaCount);

        public Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class BlockingGalleryProvider : IGallerySourceProvider
    {
        public TaskCompletionSource EnumerationStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string SourceId => "test";
        public string DisplayName => "Test";

        public async Task<int?> GetViewerMediaCountAsync(GalleryPost post, CancellationToken cancellationToken = default)
        {
            EnumerationStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 1;
        }

        public Task<Stream> OpenViewerReadAsync(GalleryPost post, int mediaIndex, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
