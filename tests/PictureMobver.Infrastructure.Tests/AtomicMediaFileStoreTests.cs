using PictureMobver.Infrastructure.Downloads;
using System.Security.Cryptography;

namespace PictureMobver.Infrastructure.Tests;

public sealed class AtomicMediaFileStoreTests
{
    [Fact]
    public async Task Saves_to_part_then_promotes_without_overwriting_existing_content()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-Atomic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new AtomicMediaFileStore();
            var destination = Path.Combine(directory, "danbooru_42.jpg");
            var original = new byte[] { 1, 2, 3, 4, 5 };
            await File.WriteAllBytesAsync(destination, new byte[] { 9, 9, 9 });
            var hash = Convert.ToHexString(SHA256.HashData(original));

            var saved = await store.SaveAtomicallyAsync(destination, original, hash);

            Assert.Equal(Path.Combine(directory, "danbooru_42_001.jpg"), saved);
            Assert.Equal(new byte[] { 9, 9, 9 }, await File.ReadAllBytesAsync(destination));
            Assert.Equal(original, await File.ReadAllBytesAsync(saved));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.part"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Reuses_an_existing_file_only_when_its_hash_matches()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-AtomicReuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new AtomicMediaFileStore();
            var destination = Path.Combine(directory, "danbooru_43.jpg");
            var content = new byte[] { 4, 3, 2, 1 };
            await File.WriteAllBytesAsync(destination, content);
            var hash = Convert.ToHexString(SHA256.HashData(content));

            var saved = await store.SaveAtomicallyAsync(destination, content, hash);

            Assert.Equal(destination, saved);
            Assert.Single(Directory.EnumerateFiles(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Rejects_content_that_does_not_match_the_supplied_hash()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-AtomicInvalid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new AtomicMediaFileStore();
            var destination = Path.Combine(directory, "danbooru_44.jpg");

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.SaveAtomicallyAsync(destination, new byte[] { 1, 2, 3 }, "00"));

            Assert.Empty(Directory.EnumerateFiles(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
