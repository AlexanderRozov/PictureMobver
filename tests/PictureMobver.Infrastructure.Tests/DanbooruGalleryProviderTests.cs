using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Gallery;
using PictureMobver.Infrastructure.Sources.EHentai;
using PictureMobver.Infrastructure.Sources.Yandere;
using PictureMobver.Infrastructure.Sources.Gelboru;
using PictureMobver.Infrastructure.Sources.Rule34;

using System.Net;
using System.Text;
using PictureMobver.Infrastructure.Sources.E621;
using PictureMobver.Infrastructure.Sources.Danboru;
using PictureMobver.Application.Gallery.Download;

namespace PictureMobver.Infrastructure.Tests;

public sealed class DanbooruGalleryProviderTests
{
    [Fact]
    public async Task DanbooruProvider_MapsPostMetadataAndTags()
    {
        const string json = """
        [{
          "id": 42,
          "file_url": "https://cdn.example.test/images/42.png",
          "large_file_url": "https://cdn.example.test/preview/42.jpg",
          "tag_string": "blue_hair smile",
          "image_width": 1200,
          "image_height": 800,
          "file_size": 345678,
          "rating": "s"
        }]
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var result = await provider.SearchAsync(new GallerySearchRequest("blue_hair", PageSize: 1));

        var post = Assert.Single(result.Posts);
        Assert.Equal(42, post.Id);
        Assert.Equal("danbooru", post.SourceId);
        Assert.Equal(new[] { "blue_hair", "smile" }, post.Tags);
        Assert.Equal(1200, post.Width);
        Assert.Equal(800, post.Height);
        Assert.Equal("s", post.Rating);
        Assert.Equal("https://cdn.example.test/preview/42.jpg", post.PreviewUrl);
    }

    [Fact]
    public async Task DanbooruProvider_KeepsPostsWhenOriginalFileUrlIsMissing()
    {
        const string json = """
        [
          {
            "id": 501,
            "file_url": null,
            "preview_file_url": "https://cdn.example.test/preview/501.jpg",
            "tag_string": "belldandy",
            "image_width": 320,
            "image_height": 240,
            "rating": "g"
          },
          {
            "id": 502,
            "file_url": null,
            "preview_file_url": null,
            "large_file_url": null,
            "tag_string": "belldandy"
          }
        ]
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/counts/posts.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"counts":{"posts":2}}""", Encoding.UTF8, "application/json")
                };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("belldandy", PageSize: 10));

        Assert.Equal(2, page.Posts.Count);
        Assert.Equal(new long[] { 501, 502 }, page.Posts.Select(post => post.Id));
        Assert.Equal("https://cdn.example.test/preview/501.jpg", page.Posts[0].PreviewUrl);
        Assert.Equal("https://cdn.example.test/preview/501.jpg", page.Posts[0].FileUrl);
        Assert.True(page.Posts[0].IsSample);
        Assert.Equal(string.Empty, page.Posts[1].PreviewUrl);
        Assert.Equal(string.Empty, page.Posts[1].FileUrl);
    }

    [Fact]
    public async Task DanbooruProvider_ReturnsExactPostCountForSourceSupportedQuery()
    {
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/counts/posts.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"counts":{"posts":1234}}""", Encoding.UTF8, "application/json")
                };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""[{"id":1,"file_url":"https://cdn.example.test/1.jpg","tag_string":"taimanin_(series)"}]""", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("taimanin_(series)", PageSize: 50));

        Assert.Equal(1234, page.TotalCount);
        Assert.True(page.IsTotalCountExact);
        Assert.Equal(25, page.TotalPages);
    }

    [Fact]
    public async Task DanbooruProvider_MarksCountApproximateWhenLocalFiltersAreApplied()
    {
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/counts/posts.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"counts":{"posts":1234}}""", Encoding.UTF8, "application/json")
                };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""[{"id":1,"file_url":"https://cdn.example.test/1.jpg","tag_string":"taimanin_(series)"}]""", Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(new GallerySearchRequest("taimanin_(series) rating:safe", PageSize: 50));

        Assert.Equal(1234, page.TotalCount);
        Assert.False(page.IsTotalCountExact);
    }

    [Fact]
    public async Task DanbooruProvider_PostFiltersAdditionalTagsAndCachesPages()
    {
        const string json = """
        [
          { "id": 1, "file_url": "https://cdn.example.test/1.jpg", "tag_string": "blue_hair green_eyes" },
          { "id": 2, "file_url": "https://cdn.example.test/2.jpg", "tag_string": "blue_hair" },
          { "id": 3, "file_url": "https://cdn.example.test/3.jpg", "tag_string": "blue_hair green_eyes furry" }
        ]
        """;
        var requests = new List<string>();
        using var client = new HttpClient(new GalleryBrowserStubHandler(request =>
        {
            if (request.RequestUri!.Query.Contains("limit=", StringComparison.Ordinal))
                requests.Add(request.RequestUri.Query);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var first = await provider.SearchAsync(new GallerySearchRequest("blue_hair green_eyes -furry", Page: 1, PageSize: 1));
        var second = await provider.SearchAsync(new GallerySearchRequest("blue_hair green_eyes -furry", Page: 2, PageSize: 1));

        Assert.Equal(1, Assert.Single(first.Posts).Id);
        Assert.Empty(second.Posts);
        Assert.Single(requests);
        Assert.Contains("tags=blue_hair", requests[0]);
    }

    [Fact]
    public async Task DanbooruProvider_AppliesOrTagGroupsAndRatingFiltersLocally()
    {
        const string json = """
        [
          { "id": 10, "file_url": "https://cdn.example.test/10.jpg", "tag_string": "blue_hair", "rating": "g" },
          { "id": 11, "file_url": "https://cdn.example.test/11.jpg", "tag_string": "red_hair", "rating": "g" },
          { "id": 12, "file_url": "https://cdn.example.test/12.jpg", "tag_string": "red_hair", "rating": "e" },
          { "id": 13, "file_url": "https://cdn.example.test/13.jpg", "tag_string": "green_hair", "rating": "g" }
        ]
        """;
        using var client = new HttpClient(new GalleryBrowserStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));
        using var provider = new DanbooruGalleryProvider(client);

        var page = await provider.SearchAsync(
            new GallerySearchRequest("~blue_hair ~red_hair rating:safe", PageSize: 10));

        Assert.Equal(new long[] { 10, 11 }, page.Posts.Select(x => x.Id));
    }

    [Fact]
    public void DanbooruProvider_RejectsNonHttpsBaseUrl()
    {
        Assert.Throws<ArgumentException>(() => new DanbooruGalleryProvider(new HttpClient(), "http://example.test"));
    }
}
