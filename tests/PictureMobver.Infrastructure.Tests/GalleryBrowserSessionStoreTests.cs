using PictureMobver.Application.Gallery;
using PictureMobver.Infrastructure.Gallery;
using Xunit;

namespace PictureMobver.Infrastructure.Tests;

public sealed class GalleryBrowserSessionStoreTests
{
    [Fact]
    public void SaveAndLoad_PreservesSearchAndThumbnailSessionState()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver-BrowserSession-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "gallery-browser-state.json");
        try
        {
            var store = new JsonGalleryBrowserSessionStore(path);
            var expected = new GalleryBrowserSessionState
            {
                SelectedSources = ["danbooru", "gelbooru"],
                IncludedTags = ["blue_hair"],
                ExcludedTags = ["watermark"],
                AdvancedQuery = "rating:s",
                Page = 12,
                ThumbnailNextIndex = 850,
                ScrollOffset = 1240.5,
                AllowLargeResultThumbnails = true,
                BackgroundThumbnailLoading = false,
                ThumbnailConcurrency = 2,
                IsPaused = true,
                LoadedThumbnailCount = 700,
                ThumbnailErrorCount = 4
            };

            store.Save(expected);
            var actual = store.Load();

            Assert.Equal(expected.SelectedSources, actual.SelectedSources);
            Assert.Equal(expected.IncludedTags, actual.IncludedTags);
            Assert.Equal(expected.ExcludedTags, actual.ExcludedTags);
            Assert.Equal(expected.AdvancedQuery, actual.AdvancedQuery);
            Assert.Equal(expected.Page, actual.Page);
            Assert.Equal(expected.ThumbnailNextIndex, actual.ThumbnailNextIndex);
            Assert.Equal(expected.ScrollOffset, actual.ScrollOffset);
            Assert.Equal(expected.AllowLargeResultThumbnails, actual.AllowLargeResultThumbnails);
            Assert.Equal(expected.BackgroundThumbnailLoading, actual.BackgroundThumbnailLoading);
            Assert.Equal(expected.ThumbnailConcurrency, actual.ThumbnailConcurrency);
            Assert.Equal(expected.IsPaused, actual.IsPaused);
            Assert.Equal(expected.LoadedThumbnailCount, actual.LoadedThumbnailCount);
            Assert.Equal(expected.ThumbnailErrorCount, actual.ThumbnailErrorCount);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
