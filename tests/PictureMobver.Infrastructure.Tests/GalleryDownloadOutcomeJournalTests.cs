using PictureMobver.Application.Results;
using PictureMobver.Infrastructure.Downloads;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryDownloadOutcomeJournalTests
{
    [Fact]
    public async Task Records_success_with_sha256_length_and_utc_check_time()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var database = Path.Combine(root, "outcomes.db");
        var file = Path.Combine(root, "image.bin");
        var bytes = "verified image payload"u8.ToArray();
        await File.WriteAllBytesAsync(file, bytes);
        try
        {
            var journal = new GalleryDownloadOutcomeJournal(database);
            var saved = await journal.RecordAsync("test", 42, 0,
                GalleryDownloadOutcomeStatus.Success, file);
            var loaded = Assert.Single(await journal.GetRecentAsync());

            Assert.Equal(bytes.LongLength, saved.ByteLength);
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), saved.Sha256);
            Assert.Equal(saved.CheckedAtUtc.ToUnixTimeMilliseconds(), loaded.CheckedAtUtc.ToUnixTimeMilliseconds());
            Assert.Equal(GalleryDownloadOutcomeStatus.Success, loaded.Status);
            Assert.True(saved.CheckedAtUtc.Offset == TimeSpan.Zero);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Record_result_returns_storage_error_when_database_directory_is_not_writable()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var blockingFile = Path.Combine(root, "not-a-directory");
        await File.WriteAllTextAsync(blockingFile, "block");
        try
        {
            var journal = new GalleryDownloadOutcomeJournal(Path.Combine(blockingFile, "outcomes.db"));
            var result = await journal.RecordResultAsync("test", 9, 0,
                GalleryDownloadOutcomeStatus.Failed, error: "transport failed");

            Assert.True(result.IsFailure);
            Assert.Equal(ErrorKind.Storage, result.Error!.Kind);
            Assert.Equal("gallery.outcome_journal.storage", result.Error.Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Record_result_preserves_caller_cancellation()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();
            var journal = new GalleryDownloadOutcomeJournal(Path.Combine(root, "outcomes.db"));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                journal.RecordResultAsync("test", 10, 0,
                    GalleryDownloadOutcomeStatus.Failed, error: "cancelled", cancellationToken: cancellation.Token));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Failed_outcome_does_not_claim_file_integrity()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var journal = new GalleryDownloadOutcomeJournal(Path.Combine(root, "outcomes.db"));
            var outcome = await journal.RecordAsync("test", 7, 0,
                GalleryDownloadOutcomeStatus.Failed, error: "HTTP 404");
            Assert.Null(outcome.ByteLength);
            Assert.Null(outcome.Sha256);
            Assert.Equal(GalleryDownloadOutcomeStatus.Failed,
                Assert.Single(await journal.GetRecentAsync()).Status);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Reduced_outcome_is_distinct_and_gallery_hash_is_deterministic()
    {
        var root = Path.Combine(Path.GetTempPath(), "PictureMobverTests", Guid.NewGuid().ToString("N"));
        var gallery = Path.Combine(root, "gallery");
        Directory.CreateDirectory(gallery);
        await File.WriteAllTextAsync(Path.Combine(gallery, "0001.jpg"), "first");
        await File.WriteAllTextAsync(Path.Combine(gallery, "0002.jpg"), "second");
        try
        {
            var journal = new GalleryDownloadOutcomeJournal(Path.Combine(root, "outcomes.db"));
            var first = await journal.RecordAsync("e-hentai", 12, 0,
                GalleryDownloadOutcomeStatus.Reduced, gallery);
            var second = await journal.RecordAsync("e-hentai", 12, 0,
                GalleryDownloadOutcomeStatus.Reduced, gallery);
            Assert.Equal(GalleryDownloadOutcomeStatus.Reduced, second.Status);
            Assert.Equal(first.ByteLength, second.ByteLength);
            Assert.Equal(first.Sha256, second.Sha256);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
