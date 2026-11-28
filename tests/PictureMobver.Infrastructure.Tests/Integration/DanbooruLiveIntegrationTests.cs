using System.Net;
using PictureMobver.Infrastructure.Sources;

namespace PictureMobver.Infrastructure.Tests.Integration;

/// <summary>
/// Live tests against the public Danbooru service. Enable with
/// PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1.
/// </summary>
public sealed class DanbooruLiveIntegrationTests
{
    private const string RequiredTag = "blue_hair";

    [LiveGalleryFact]
    public async Task LiveApi_SearchByTag_ReturnsMatchingPostsAndMetadata()
    {
        using var provider = new DanbooruGalleryProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var page = await provider.SearchAsync(
            new PictureMobver.Core.Models.GallerySearchRequest(RequiredTag, Page: 1, PageSize: 10),
            timeout.Token);

        Assert.NotEmpty(page.Posts);
        Assert.All(page.Posts, post =>
        {
            Assert.Equal("danbooru", post.SourceId);
            Assert.True(post.Id > 0);
            Assert.Contains(RequiredTag, post.Tags, StringComparer.OrdinalIgnoreCase);
            Assert.StartsWith("https://", post.PreviewUrl, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("https://", post.FileUrl, StringComparison.OrdinalIgnoreCase);
        });
    }

    [LiveGalleryFact]
    public async Task LiveApi_TagAutocomplete_ReturnsMatchingTagNames()
    {
        using var provider = new DanbooruGalleryProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var suggestions = await provider.SuggestTagsAsync("blue_h", timeout.Token);

        Assert.NotEmpty(suggestions);
        Assert.Contains(suggestions, tag => tag.StartsWith("blue_h", StringComparison.OrdinalIgnoreCase));
    }

    [LiveGalleryFact]
    public async Task LiveCdn_OpenPreview_ReturnsImageBytes()
    {
        using var provider = new DanbooruGalleryProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));

        var page = await provider.SearchAsync(
            new PictureMobver.Core.Models.GallerySearchRequest(RequiredTag, Page: 1, PageSize: 10),
            timeout.Token);
        var post = Assert.Single(page.Posts.Where(x =>
            !string.IsNullOrWhiteSpace(x.PreviewUrl) &&
            (x.FileSize is null || x.FileSize <= 20 * 1024 * 1024)));

        await using var stream = await provider.OpenReadAsync(new Uri(post.PreviewUrl), timeout.Token);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, timeout.Token);

        Assert.True(buffer.Length > 0, "Danbooru CDN returned an empty preview response.");
    }

    [LiveGalleryFact]
    public async Task LiveCdn_DownloadOriginal_WritesNonEmptyFile()
    {
        using var provider = new DanbooruGalleryProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var directory = Path.Combine(Path.GetTempPath(), "PictureMobver.LiveGalleryTests", Guid.NewGuid().ToString("N"));

        try
        {
            var page = await provider.SearchAsync(
                new PictureMobver.Core.Models.GallerySearchRequest(RequiredTag, Page: 1, PageSize: 10),
                timeout.Token);
            var post = Assert.Single(page.Posts.Where(x => x.FileSize is > 0 and <= 5 * 1024 * 1024));

            var path = await provider.DownloadAsync(post, directory, timeout.Token);

            Assert.True(File.Exists(path));
            Assert.True(new FileInfo(path).Length > 0);
            Assert.EndsWith($"danbooru_{post.Id}{post.FileExtension}", path, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}

/// <summary>Skips live-network tests during the normal offline test run.</summary>
public sealed class LiveGalleryFactAttribute : FactAttribute
{
    public LiveGalleryFactAttribute()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS"),
                "1",
                StringComparison.Ordinal))
        {
            Skip = "Set PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1 to run tests against the live Danbooru API and CDN.";
        }
    }
}
