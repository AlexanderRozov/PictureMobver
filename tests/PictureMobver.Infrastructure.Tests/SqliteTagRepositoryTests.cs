using PictureMobver.Core.Media;
using PictureMobver.Core.Tags;
using PictureMobver.Infrastructure.Media;
using PictureMobver.Infrastructure.Tags;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SqliteTagRepositoryTests
{
    [Fact]
    public async Task GetOrCreateAsync_NormalizesCaseAndNamespace()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var repository = new SqliteTagRepository(Path.Combine(directory, "media.db"));

            var first = await repository.GetOrCreateAsync("Artist", "Some Artist");
            var second = await repository.GetOrCreateAsync("artist", "SOME ARTIST");
            var matches = await repository.SearchAsync("artist:some");

            Assert.Equal(first.Id, second.Id);
            Assert.Equal("artist", first.Namespace);
            Assert.Single(matches);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveAsync_CanRemoveProviderAssignmentWithoutRemovingLocalAssignment()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "media.db");
            var asset = await RegisterAssetAsync(databasePath);
            var tags = new SqliteTagRepository(databasePath);
            var tag = await tags.GetOrCreateAsync("status", "favorite");
            var now = DateTimeOffset.UtcNow;

            await tags.AssignAsync([
                new MediaTagAssignment(asset.Id, tag.Id, TagOrigin.Local, null, null, null, now),
                new MediaTagAssignment(asset.Id, tag.Id, TagOrigin.Provider, "danbooru", "favorite", 1, now)
            ]);
            await tags.RemoveAsync(asset.Id, tag.Id, TagOrigin.Provider, "danbooru");

            var remaining = await tags.GetAssetTagsAsync(asset.Id);
            var assignment = Assert.Single(remaining);
            Assert.Equal(TagOrigin.Local, assignment.Origin);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GetAssignmentsByLocationPathsAsync_ReturnsLocalAndProviderTagsForIndexedFiles()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "media.db");
            var asset = await RegisterAssetAsync(databasePath);
            var media = new SqliteMediaLibraryRepository(databasePath);
            var location = Assert.Single(await media.GetLocationsAsync(asset.Id));
            var tags = new SqliteTagRepository(databasePath);
            var local = await tags.GetOrCreateAsync("character", "heroine");
            var provider = await tags.GetOrCreateAsync("", "blue_hair");
            var now = DateTimeOffset.UtcNow;

            await tags.AssignAsync([
                new MediaTagAssignment(asset.Id, local.Id, TagOrigin.Local, null, "character:heroine", null, now),
                new MediaTagAssignment(asset.Id, provider.Id, TagOrigin.Provider, "danbooru", "blue_hair", 1, now)
            ]);

            var result = await tags.GetAssignmentsByLocationPathsAsync([
                location.FullPath,
                Path.Combine(directory, "missing.png"),
                location.FullPath
            ]);

            var assignments = Assert.Single(result);
            Assert.Equal(location.FullPath, assignments.Key);
            Assert.Equal(2, assignments.Value.Count);
            Assert.Contains(assignments.Value, value => value.Origin == TagOrigin.Local);
            Assert.Contains(assignments.Value, value =>
                value.Origin == TagOrigin.Provider && value.SourceId == "danbooru");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AddAliasAsync_RejectsAliasCycles()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var tags = new SqliteTagRepository(Path.Combine(directory, "media.db"));
            var first = await tags.GetOrCreateAsync("", "first");
            var second = await tags.GetOrCreateAsync("", "second");

            await tags.AddAliasAsync(first.Id, second.Id);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => tags.AddAliasAsync(second.Id, first.Id));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AddParentAsync_RejectsParentCycles()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var tags = new SqliteTagRepository(Path.Combine(directory, "media.db"));
            var child = await tags.GetOrCreateAsync("character", "child");
            var parent = await tags.GetOrCreateAsync("series", "parent");

            await tags.AddParentAsync(child.Id, parent.Id);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => tags.AddParentAsync(parent.Id, child.Id));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MergeAsync_MovesAssignmentsAndKeepsSourceAsAlias()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(directory, "media.db");
            var asset = await RegisterAssetAsync(databasePath);
            var tags = new SqliteTagRepository(databasePath);
            var source = await tags.GetOrCreateAsync("artist", "old_name");
            var target = await tags.GetOrCreateAsync("artist", "canonical_name");
            await tags.AssignAsync([
                new MediaTagAssignment(asset.Id, source.Id, TagOrigin.Local, null, null, null, DateTimeOffset.UtcNow)
            ]);

            await tags.MergeAsync(source.Id, target.Id);

            var assignments = await tags.GetAssetTagsAsync(asset.Id);
            Assert.Equal(target.Id, Assert.Single(assignments).TagId);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => tags.AddAliasAsync(target.Id, source.Id));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<MediaAsset> RegisterAssetAsync(string databasePath)
    {
        var now = DateTimeOffset.UtcNow;
        var asset = new MediaAsset(
            Guid.NewGuid(), new string('F', 64), null, null, null, false,
            32, 32, "PNG", 256, now, now);
        var location = new MediaLocation(
            Guid.NewGuid(), asset.Id, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png"),
            256, DateTime.UtcNow, now, true);
        return await new SqliteMediaLibraryRepository(databasePath).RegisterAsync(asset, location);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tag-repository-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
