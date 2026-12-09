using PictureMobver.Core.Media;
using PictureMobver.Infrastructure.Media;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SqliteMediaLibraryRepositoryTests
{
    [Fact]
    public async Task RegisterAsync_ReusesAssetForSameShaAndTracksMultipleLocations()
    {
        var directory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(directory, "media.db");
        try
        {
            var repository = new SqliteMediaLibraryRepository(databasePath);
            var first = CreateAsset("A");
            var firstLocation = CreateLocation(first.Id, Path.Combine(directory, "one.png"));
            var registered = await repository.RegisterAsync(first, firstLocation);

            var second = CreateAsset("A");
            var secondLocation = CreateLocation(second.Id, Path.Combine(directory, "two.png"));
            var registeredAgain = await repository.RegisterAsync(second, secondLocation);

            Assert.Equal(registered.Id, registeredAgain.Id);
            var locations = await repository.GetLocationsAsync(registered.Id);
            Assert.Equal(2, locations.Count);
        }
        finally
        {
            SqliteConnectionClearPool(databasePath);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RegisterAsync_UpdatesLocationWhenPathNowContainsDifferentAsset()
    {
        var directory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(directory, "media.db");
        try
        {
            var repository = new SqliteMediaLibraryRepository(databasePath);
            var path = Path.Combine(directory, "image.png");
            var firstAsset = CreateAsset("A");
            var first = await repository.RegisterAsync(
                firstAsset, CreateLocation(firstAsset.Id, path));
            var secondAsset = CreateAsset("B");
            var second = await repository.RegisterAsync(
                secondAsset, CreateLocation(secondAsset.Id, path));

            Assert.NotEqual(first.Id, second.Id);
            var location = await repository.FindLocationByPathAsync(path);
            Assert.NotNull(location);
            Assert.Equal(second.Id, location.AssetId);
        }
        finally
        {
            SqliteConnectionClearPool(databasePath);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TwoRepositoryInstances_CanInitializeAndRegisterConcurrently()
    {
        var directory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(directory, "media.db");
        try
        {
            var firstRepository = new SqliteMediaLibraryRepository(databasePath);
            var secondRepository = new SqliteMediaLibraryRepository(databasePath);
            var assetA = CreateAsset("D");
            var assetB = CreateAsset("D");

            var registrations = await Task.WhenAll(
                firstRepository.RegisterAsync(assetA, CreateLocation(assetA.Id, Path.Combine(directory, "a.png"))),
                secondRepository.RegisterAsync(assetB, CreateLocation(assetB.Id, Path.Combine(directory, "b.png"))));

            Assert.Equal(registrations[0].Id, registrations[1].Id);
            Assert.Equal(2, (await firstRepository.GetLocationsAsync(registrations[0].Id)).Count);
        }
        finally
        {
            SqliteConnectionClearPool(databasePath);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MarkLocationUnavailable_DoesNotDeleteAssetOrLocation()
    {
        var directory = CreateTemporaryDirectory();
        var databasePath = Path.Combine(directory, "media.db");
        try
        {
            var repository = new SqliteMediaLibraryRepository(databasePath);
            var asset = CreateAsset("C");
            var path = Path.Combine(directory, "missing.png");
            await repository.RegisterAsync(asset, CreateLocation(asset.Id, path));

            await repository.MarkLocationUnavailableAsync(path);

            var location = await repository.FindLocationByPathAsync(path);
            Assert.NotNull(location);
            Assert.False(location.IsAvailable);
            Assert.NotNull(await repository.FindBySha256Async(asset.Sha256));
        }
        finally
        {
            SqliteConnectionClearPool(databasePath);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static MediaAsset CreateAsset(string character)
    {
        var now = DateTimeOffset.UtcNow;
        return new MediaAsset(
            Guid.NewGuid(),
            new string(character[0], 64),
            null,
            0x1234,
            0x5678,
            false,
            640,
            480,
            "PNG",
            1024,
            now,
            now);
    }

    private static MediaLocation CreateLocation(Guid assetId, string path) =>
        CreateLocationForPath(assetId, path);

    private static MediaLocation CreateLocationForPath(Guid assetId, string path) =>
        new(Guid.NewGuid(), assetId, path, 1024, DateTime.UtcNow, DateTimeOffset.UtcNow, true);

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"media-library-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void SqliteConnectionClearPool(string databasePath)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
