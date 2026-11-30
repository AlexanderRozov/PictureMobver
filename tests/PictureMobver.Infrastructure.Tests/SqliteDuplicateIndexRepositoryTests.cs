using PictureMobver.Core.Duplicates;
using PictureMobver.Infrastructure.Duplicates;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SqliteDuplicateIndexRepositoryTests
{
    [Fact]
    public async Task Repository_PersistsRootsHashesAndLastCompletedResult()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"duplicate-index-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "index.db");
        try
        {
            var repository = new SqliteDuplicateIndexRepository(databasePath);
            var root = Path.Combine(directory, "images");
            await repository.AddPersistentRootAsync(root);

            var roots = await repository.GetPersistentRootsAsync();
            Assert.Equal(root, Assert.Single(roots).Path);

            var file = new DuplicateFileRecord(
                Path.Combine(root, "image.png"), 123, DateTime.UnixEpoch,
                new string('A', 64), ulong.MaxValue, 0x1234, false, 640, 480, "PNG");
            await repository.SaveCachedFilesAsync([file]);

            var cached = await repository.GetCachedFileAsync(file.FullPath, file.SizeBytes, file.LastWriteTimeUtc);
            Assert.NotNull(cached);
            Assert.Equal(file.Sha256, cached.Sha256);
            Assert.Equal(file.PHash, cached.PHash);
            Assert.Equal(file.DHash, cached.DHash);

            var scan = new DuplicateScanResult(
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                [file],
                [],
                [],
                [],
                PHashDistanceThreshold: 12,
                DHashDistanceThreshold: 6);
            await repository.SaveLastCompletedScanAsync(scan);

            var restored = await repository.LoadLastCompletedScanAsync();
            Assert.NotNull(restored);
            Assert.Equal(file.FullPath, Assert.Single(restored.Files).FullPath);
            Assert.Equal(12, restored.PHashDistanceThreshold);
            Assert.Equal(6, restored.DHashDistanceThreshold);

            await repository.ClearLastCompletedScanAsync();
            Assert.Null(await repository.LoadLastCompletedScanAsync());
        }
        finally
        {
            // The unique temporary folder is intentionally left for OS cleanup because
            // SQLite connection pooling may retain a handle briefly on Windows.
        }
    }
}
