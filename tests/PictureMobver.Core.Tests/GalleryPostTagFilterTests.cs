using PictureMobver.Core.Models;

namespace PictureMobver.Core.Tests;

public sealed class GalleryPostTagFilterTests
{
    [Fact]
    public void IsExcludedByTags_MatchesAnyTagCaseInsensitively()
    {
        var post = CreatePost("danbooru", ["blue_hair", "watermark", "smile"]);

        Assert.True(GalleryPostTagFilter.IsExcludedByTags(post, ["watermark"]));
        Assert.True(GalleryPostTagFilter.IsExcludedByTags(post, ["furry", "SMILE"]));
    }

    [Fact]
    public void IsExcludedByTags_DoesNotMatchPartialBooruTag()
    {
        var post = CreatePost("gelbooru", ["cat_girl", "blue_eyes"]);

        Assert.False(GalleryPostTagFilter.IsExcludedByTags(post, ["cat"]));
        Assert.False(GalleryPostTagFilter.IsExcludedByTags(post, ["girl_blue"]));
    }

    [Fact]
    public void IsExcludedByTags_UsesWholeWordsForEHentaiGalleryTitles()
    {
        var post = CreatePost("e-hentai", ["The Cat and Blue Hair Collection"]);

        Assert.True(GalleryPostTagFilter.IsExcludedByTags(post, ["blue_hair"]));
        Assert.True(GalleryPostTagFilter.IsExcludedByTags(post, ["cat"]));
        Assert.False(GalleryPostTagFilter.IsExcludedByTags(post, ["art"]));
        Assert.False(GalleryPostTagFilter.IsExcludedByTags(post, ["blue_eye"]));
    }

    [Fact]
    public void IsExcludedByTags_ReturnsFalseWhenNoExclusionsAreConfigured()
    {
        var post = CreatePost("e621", ["wolf", "solo"]);

        Assert.False(GalleryPostTagFilter.IsExcludedByTags(post, []));
    }


    [Fact]
    public void Matches_RequiresEveryIncludedTagAndRejectsAnyExcludedTag()
    {
        var post = CreatePost("danbooru", ["blue_hair", "smile", "solo"]);

        Assert.True(GalleryPostTagFilter.Matches(post, ["blue_hair", "SMILE"], []));
        Assert.False(GalleryPostTagFilter.Matches(post, ["blue_hair", "furry"], []));
        Assert.False(GalleryPostTagFilter.Matches(post, ["blue_hair"], ["solo"]));
        Assert.True(GalleryPostTagFilter.Matches(post, [], []));
    }

    [Fact]
    public void Matches_UsesWholeWordsForEHentaiTitleTags()
    {
        var post = CreatePost("e-hentai", ["The Cat and Blue Hair Collection"]);

        Assert.True(GalleryPostTagFilter.Matches(post, ["blue_hair", "cat"], []));
        Assert.False(GalleryPostTagFilter.Matches(post, ["art"], []));
    }

    [Fact]
    public void Matches_UsesLocalTagsAsAdditionalMetadata()
    {
        var post = CreatePost("danbooru", ["blue_hair", "smile"]);
        var localTags = new[] { "character:heroine", "favorite" };

        Assert.True(GalleryPostTagFilter.Matches(
            post, localTags, ["character:heroine", "blue_hair"], []));
        Assert.False(GalleryPostTagFilter.Matches(
            post, localTags, ["character:heroine", "watermark"], []));
        Assert.False(GalleryPostTagFilter.Matches(
            post, localTags, [], ["favorite"]));
        Assert.True(GalleryPostTagFilter.Matches(post, localTags, [], []));
    }


    private static GalleryPost CreatePost(string sourceId, IReadOnlyList<string> tags) =>
        new(sourceId, 1, "https://example.test/preview.jpg", "https://example.test/image.jpg",
            tags, 100, 100, 1024, "s", ".jpg");
}
