using PictureMobver.App.Features.LocalLibrary;
using PictureMobver.Core;
using Xunit;

namespace PictureMobver.App.Tests;

public sealed class LocalLibrarySearchTests
{
    [Fact]
    public void Matches_NamePrefix_UsesOnlyFileName()
    {
        var image = CreateImage("hero.png", ["villain"], ["artist:sample"]);

        Assert.True(LocalLibrarySearch.Matches(image, "name:hero", [], []));
        Assert.False(LocalLibrarySearch.Matches(image, "name:villain", [], []));
    }

    [Theory]
    [InlineData("ext:png", true)]
    [InlineData("ext:.PNG", true)]
    [InlineData("ext:jpg", false)]
    public void Matches_ExtensionPrefix_IsCaseInsensitive(string query, bool expected)
    {
        var image = CreateImage("hero.PNG");

        Assert.Equal(expected, LocalLibrarySearch.Matches(image, query, [], []));
    }

    [Fact]
    public void Matches_LocalAndSourcePrefixes_KeepTagOriginsSeparate()
    {
        var image = CreateImage("hero.png", ["blue hair"], ["danbooru:solo"]);

        Assert.True(LocalLibrarySearch.Matches(image, "local:blue", [], []));
        Assert.False(LocalLibrarySearch.Matches(image, "local:solo", [], []));
        Assert.True(LocalLibrarySearch.Matches(image, "source:solo", [], []));
        Assert.False(LocalLibrarySearch.Matches(image, "source:blue", [], []));
    }

    [Fact]
    public void Matches_TagPrefix_SearchesBothTagOrigins()
    {
        var image = CreateImage("hero.png", ["blue hair"], ["danbooru:solo"]);

        Assert.True(LocalLibrarySearch.Matches(image, "tag:blue", [], []));
        Assert.True(LocalLibrarySearch.Matches(image, "tag:solo", [], []));
    }

    [Fact]
    public void Matches_UnqualifiedTerm_SearchesNameExtensionAndTags()
    {
        var image = CreateImage("hero.png", ["blue hair"], ["danbooru:solo"]);

        Assert.True(LocalLibrarySearch.Matches(image, "hero", [], []));
        Assert.True(LocalLibrarySearch.Matches(image, "png", [], []));
        Assert.True(LocalLibrarySearch.Matches(image, "blue", [], []));
        Assert.True(LocalLibrarySearch.Matches(image, "solo", [], []));
        Assert.False(LocalLibrarySearch.Matches(image, "landscape", [], []));
    }

    [Fact]
    public void Matches_QuotedPhrase_IsOneSearchTerm()
    {
        var image = CreateImage("red fox.png");

        Assert.True(LocalLibrarySearch.Matches(image, "\"red fox\"", [], []));
        Assert.False(LocalLibrarySearch.Matches(image, "\"red wolf\"", [], []));
    }

    [Fact]
    public void Matches_NegativeTerm_ExcludesMatchingImages()
    {
        var image = CreateImage("hero.png", ["blue hair"]);

        Assert.True(LocalLibrarySearch.Matches(image, "hero -local:red", [], []));
        Assert.False(LocalLibrarySearch.Matches(image, "hero -local:blue", [], []));
    }

    [Fact]
    public void Matches_InvalidRegularExpression_DoesNotMatch()
    {
        var image = CreateImage("hero.png");

        Assert.False(LocalLibrarySearch.Matches(image, "re:[", [], []));
    }

    [Fact]
    public void Matches_ExplicitTagFilters_AreAppliedAlongsideTextQuery()
    {
        var image = CreateImage("hero.png", ["blue hair", "solo"]);

        Assert.True(LocalLibrarySearch.Matches(image, "hero", ["blue"], ["landscape"]));
        Assert.False(LocalLibrarySearch.Matches(image, "hero", ["landscape"], []));
        Assert.False(LocalLibrarySearch.Matches(image, "hero", [], ["solo"]));
    }

    [Theory]
    [InlineData("hero", true)]
    [InlineData("tag:blue", true)]
    [InlineData("local:blue", true)]
    [InlineData("source:solo", true)]
    [InlineData("-blue", true)]
    [InlineData("name:hero", false)]
    [InlineData("ext:png", false)]
    [InlineData("re:^hero", false)]
    [InlineData("", false)]
    public void RequiresTagMetadata_OnlyForQueriesThatCanMatchTags(string query, bool expected)
    {
        Assert.Equal(expected, LocalLibrarySearch.RequiresTagMetadata(query, false));
    }

    [Fact]
    public void RequiresTagMetadata_ExplicitTagFiltersAlwaysRequireMetadata()
    {
        Assert.True(LocalLibrarySearch.RequiresTagMetadata("name:hero", true));
        Assert.True(LocalLibrarySearch.RequiresTagMetadata("", true));
    }

    private static ImageFileRecord CreateImage(
        string fileName,
        IReadOnlyList<string>? localTags = null,
        IReadOnlyList<string>? providerTags = null) =>
        new($@"C:\Images\{fileName}", 1024, DateTime.UnixEpoch)
        {
            LocalTags = localTags ?? [],
            ProviderTags = providerTags ?? []
        };
}
