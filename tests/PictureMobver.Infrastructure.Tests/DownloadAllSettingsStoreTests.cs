using PictureMobver.Application.Gallery;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Infrastructure.Gallery;
using Xunit;

namespace PictureMobver.Infrastructure.Tests;

public sealed class DownloadAllSettingsStoreTests
{
    [Fact]
    public void SaveAndLoad_PreservesExistingSettingsAndResumableSessionShape()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-Settings-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "gallery-download-all.json");
        try
        {
            var store = new JsonDownloadAllSettingsStore(path);
            var expected = new GalleryDownloadAllSettings
            {
                Destination = directory,
                Rule34ApiKey = "test-key",
                Rule34UserId = "123",
                Lanes = 2,
                DownloadExtensions = [".jpg", ".png"],
                IgnoredExtensions = [".gif"],
                Session = new GalleryDownloadAllSession
                {
                    Active = true,
                    Tags = ["blue_hair", "solo"],
                    AdvancedQuery = "rating:s",
                    SourceIds = ["danbooru", "gelbooru"],
                    Page = 7,
                    PageSize = 100
                }
            };

            store.Save(expected);
            var actual = store.Load();

            Assert.Equal(expected.Destination, actual.Destination);
            Assert.Equal(expected.Rule34ApiKey, actual.Rule34ApiKey);
            Assert.Equal(expected.Rule34UserId, actual.Rule34UserId);
            Assert.Equal(expected.Lanes, actual.Lanes);
            Assert.Equal(expected.DownloadExtensions, actual.DownloadExtensions);
            Assert.Equal(expected.IgnoredExtensions, actual.IgnoredExtensions);
            Assert.NotNull(actual.Session);
            Assert.Equal(expected.Session!.Active, actual.Session!.Active);
            Assert.Equal(expected.Session.Tags, actual.Session.Tags);
            Assert.Equal(expected.Session.AdvancedQuery, actual.Session.AdvancedQuery);
            Assert.Equal(expected.Session.SourceIds, actual.Session.SourceIds);
            Assert.Equal(expected.Session.Page, actual.Session.Page);
            Assert.Equal(expected.Session.PageSize, actual.Session.PageSize);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
