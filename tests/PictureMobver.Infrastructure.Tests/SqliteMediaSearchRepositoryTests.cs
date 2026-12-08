using PictureMobver.Core.Media;
using PictureMobver.Core.Tags;
using PictureMobver.Infrastructure.Media;
using PictureMobver.Infrastructure.Tags;
using System.Security.Cryptography;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SqliteMediaSearchRepositoryTests
{
    [Fact]
    public async Task SearchAsync_SupportsAndOrNotAliasesAndDescendants()
    {
        var directory = CreateDirectory();
        var database = Path.Combine(directory, "library.db");
        try
        {
            var media = new SqliteMediaLibraryRepository(database);
            var tags = new SqliteTagRepository(database);
            var search = new SqliteMediaSearchRepository(database);
            var assets = new[]
            {
                await Register(media, directory, "A"),
                await Register(media, directory, "B"),
                await Register(media, directory, "C")
            };
            var character = await tags.GetOrCreateAsync("", "character");
            var blue = await tags.GetOrCreateAsync("", "blue_hair");
            var red = await tags.GetOrCreateAsync("", "red_hair");
            var excluded = await tags.GetOrCreateAsync("", "explicit");
            var alias = await tags.GetOrCreateAsync("", "bluehair");
            await tags.AddParentAsync(blue.Id, character.Id);
            await tags.AddAliasAsync(alias.Id, blue.Id);

            await tags.AssignAsync([
                Assignment(assets[0].Id, blue.Id),
                Assignment(assets[0].Id, excluded.Id),
                Assignment(assets[1].Id, red.Id),
                Assignment(assets[2].Id, alias.Id)
            ]);

            var andNot = await search.SearchAsync(new MediaSearchQuery(
                RequiredTags: [character.Id],
                ExcludedTags: [excluded.Id],
                IncludeDescendants: true));
            Assert.Single(andNot);
            // The only non-excluded descendant is the blue_hair alias assignment on asset C.
            Assert.Equal(assets[2].Id, andNot[0].Asset.Id);

            var aliasMatch = await search.SearchAsync(new MediaSearchQuery(
                RequiredTags: [blue.Id]));
            Assert.Equal(2, aliasMatch.Count);

            var orMatch = await search.SearchAsync(new MediaSearchQuery(
                AnyOfGroups: new IReadOnlyCollection<Guid>[]
                {
                    new[] { blue.Id },
                    new[] { red.Id }
                },
                IncludeDescendants: true));
            Assert.Equal(3, orMatch.Count);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SearchAsync_PaginatesAndCountIgnoresPageWindow()
    {
        var directory = CreateDirectory();
        var database = Path.Combine(directory, "library.db");
        try
        {
            var media = new SqliteMediaLibraryRepository(database);
            var tags = new SqliteTagRepository(database);
            var search = new SqliteMediaSearchRepository(database);
            var tag = await tags.GetOrCreateAsync("", "landscape");
            for (var i = 0; i < 5; i++)
            {
                var asset = await Register(media, directory, i.ToString());
                await tags.AssignAsync([Assignment(asset.Id, tag.Id)]);
            }

            var query = new MediaSearchQuery(RequiredTags: [tag.Id], Limit: 2, Offset: 2);
            Assert.Equal(5, await search.CountAsync(query));
            Assert.Equal(2, (await search.SearchAsync(query)).Count);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static MediaTagAssignment Assignment(Guid asset, Guid tag) =>
        new(asset, tag, TagOrigin.Local, "test", null, null, DateTimeOffset.UtcNow);

    private static async Task<MediaAsset> Register(
        SqliteMediaLibraryRepository repository, string directory, string suffix)
    {
        var now = DateTimeOffset.UtcNow;
        var sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(suffix)));
        var asset = new MediaAsset(Guid.NewGuid(), sha256,
            null, null, null, false, 640, 480, "PNG", 1000, now, now);
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".png");
        return await repository.RegisterAsync(asset,
            new MediaLocation(Guid.NewGuid(), asset.Id, path, 1000, DateTime.UtcNow, now, true));
    }

    private static string CreateDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "media-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
