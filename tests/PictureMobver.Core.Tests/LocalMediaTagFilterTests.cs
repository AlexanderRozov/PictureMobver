using PictureMobver.Core.Models;

namespace PictureMobver.Core.Tests;

public sealed class LocalMediaTagFilterTests
{
    [Fact]
    public void Matches_RequiresEveryIncludedTag()
    {
        var result = LocalMediaTagFilter.Matches(
            ["character:heroine", "favorite"],
            ["danbooru: blue_hair"],
            ["favorite", "blue_hair"],
            []);

        Assert.True(result);
    }

    [Fact]
    public void Matches_RejectsAssetWhenAnyExcludedTagIsPresent()
    {
        var result = LocalMediaTagFilter.Matches(
            ["character:heroine"],
            ["danbooru: blue_hair", "gelbooru: watermark"],
            ["character:heroine"],
            ["watermark"]);

        Assert.False(result);
    }

    [Fact]
    public void Matches_IsCaseInsensitiveAndTreatsSpacesAsUnderscores()
    {
        var result = LocalMediaTagFilter.Matches(
            ["Blue Hair"],
            [],
            ["blue_hair"],
            []);

        Assert.True(result);
    }

    [Fact]
    public void Matches_ReturnsTrueWhenNoTagRulesAreSelected()
    {
        Assert.True(LocalMediaTagFilter.Matches(
            ["favorite"], [], [], []));
    }
}
