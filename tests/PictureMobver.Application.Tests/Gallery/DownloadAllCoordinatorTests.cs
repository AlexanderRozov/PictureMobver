using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class DownloadAllCoordinatorTests
{
    [Fact]
    public async Task EnqueueAsync_DownloadsPostAndRecordsSuccess()
    {
        var destination = CreateTempDirectory();
        try
        {
            var provider = new FakeGalleryProvider();
            var outcomes = new FakeOutcomeRecorder();
            var coordinator = CreateCoordinator(provider, outcomes);
            await using var run = coordinator.Start(CreateOptions(destination));

            var post = CreatePost(101);
            await run.EnqueueAsync(post, 1, null, false, false);
            run.CompleteDiscovery();
            await run.Completion;

            Assert.Equal(1, run.CurrentProgress.Downloaded);
            Assert.Equal(1, provider.DownloadCount);
            Assert.Contains(outcomes.Entries, entry =>
                entry.Status == GalleryOutcomeStatus.Success && entry.PostId == post.Id);
            Assert.True(File.Exists(Path.Combine(destination, "danbooru_101.jpg")));
        }
        finally
        {
            Directory.Delete(destination, recursive: true);
        }
    }

    [Fact]
    public async Task EnqueueAsync_DuplicateTargetIsCountedAsSkipped()
    {
        var destination = CreateTempDirectory();
        try
        {
            var provider = new FakeGalleryProvider();
            var coordinator = CreateCoordinator(provider, new FakeOutcomeRecorder());
            await using var run = coordinator.Start(CreateOptions(destination));
            var post = CreatePost(102);

            await run.EnqueueAsync(post, 1, null, false, false);
            await run.EnqueueAsync(post, 1, null, false, false);
            run.CompleteDiscovery();
            await run.Completion;

            Assert.Equal(1, provider.DownloadCount);
            Assert.Equal(1, run.CurrentProgress.Skipped);
            Assert.Equal(2, run.CurrentProgress.Total);
        }
        finally
        {
            Directory.Delete(destination, recursive: true);
        }
    }

    [Fact]
    public async Task EnqueueAsync_DisallowedExtensionIsSkippedWithoutCallingProvider()
    {
        var destination = CreateTempDirectory();
        try
        {
            var provider = new FakeGalleryProvider();
            var coordinator = CreateCoordinator(provider, new FakeOutcomeRecorder());
            var options = CreateOptions(destination) with
            {
                ExtensionPolicy = new DownloadExtensionPolicy([".jpg"], [])
            };
            await using var run = coordinator.Start(options);

            await run.EnqueueAsync(CreatePost(103, ".txt"), 1, null, false, false);
            run.CompleteDiscovery();
            await run.Completion;

            Assert.Equal(0, provider.DownloadCount);
            Assert.Equal(1, run.CurrentProgress.Skipped);
        }
        finally
        {
            Directory.Delete(destination, recursive: true);
        }
    }

    private static DownloadAllCoordinator CreateCoordinator(
        FakeGalleryProvider provider,
        FakeOutcomeRecorder outcomes) =>
        new(
            new GallerySourceProviderRegistry([provider]),
            new GalleryPostDownloadService(maxAttempts: 1),
            outcomes,
            new FakeFailureLog());

    private static DownloadAllOptions CreateOptions(string destination) =>
        new(
            destination,
            LaneCount: 1,
            PageLimit: 0,
            ImageLimit: 0,
            ChannelCapacity: 8,
            SourceIds: ["danbooru"],
            ExistingTargetStems: [],
            ExtensionPolicy: DownloadExtensionPolicy.Default);

    private static GalleryPost CreatePost(long id, string extension = ".jpg") =>
        new("danbooru", id, "https://example.test/preview.jpg",
            $"https://example.test/{id}{extension}", [], 100, 100, 100,
            "safe", extension);

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PictureMobver-DownloadAll-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeGalleryProvider : IGallerySourceProvider
    {
        public string SourceId => "danbooru";
        public string DisplayName => "Fake Danbooru";
        public int DownloadCount { get; private set; }

        public Task<GallerySearchPage> SearchAsync(
            GallerySearchRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SuggestTagsAsync(
            string prefix,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream());

        public Task<int?> GetViewerMediaCountAsync(
            GalleryPost post,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<int?>(1);

        public Task<Stream> OpenViewerReadAsync(
            GalleryPost post,
            int mediaIndex,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream());

        public Task<string> DownloadAsync(
            GalleryPost post,
            string destinationDirectory,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(destinationDirectory);
            var path = Path.Combine(destinationDirectory, $"{SourceId}_{post.Id}.jpg");
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            DownloadCount++;
            return Task.FromResult(path);
        }
    }

    private sealed class FakeOutcomeRecorder : IGalleryDownloadOutcomeRecorder
    {
        public List<OutcomeEntry> Entries { get; } = [];

        public Task RecordAsync(
            string sourceId,
            long postId,
            int mediaIndex,
            GalleryOutcomeStatus status,
            string? filePath,
            string? error,
            CancellationToken cancellationToken = default)
        {
            Entries.Add(new OutcomeEntry(postId, status));
            return Task.CompletedTask;
        }
    }

    private sealed record OutcomeEntry(long PostId, GalleryOutcomeStatus Status);

    private sealed class FakeFailureLog : IDownloadAllFailureLog
    {
        public Task AppendAsync(
            string destination,
            int page,
            GalleryPost post,
            string? error,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
