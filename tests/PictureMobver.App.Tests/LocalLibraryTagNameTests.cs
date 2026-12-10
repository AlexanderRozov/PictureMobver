using PictureMobver.App.Features.LocalLibrary;
using Xunit;

namespace PictureMobver.App.Tests;

public sealed class LocalLibraryTagNameTests
{
    [Theory]
    [InlineData(null, "", "")]
    [InlineData("", "", "")]
    [InlineData("  ", "", "")]
    [InlineData("blue hair", "", "blue_hair")]
    [InlineData("  character : blue hair  ", "character", "blue_hair")]
    [InlineData("artist:John Doe", "artist", "John_Doe")]
    public void Parse_NormalizesNamespaceAndName(
        string? input,
        string expectedNamespace,
        string expectedName)
    {
        var result = LocalLibraryTagName.Parse(input);

        Assert.Equal(expectedNamespace, result.Namespace);
        Assert.Equal(expectedName, result.Name);
    }

    [Theory]
    [InlineData(":tag", "", ":tag")]
    [InlineData("namespace:", "", "namespace:")]
    public void Parse_WithoutNonEmptyNamespaceAndName_TreatsInputAsUnqualified(
        string input,
        string expectedNamespace,
        string expectedName)
    {
        var result = LocalLibraryTagName.Parse(input);

        Assert.Equal(expectedNamespace, result.Namespace);
        Assert.Equal(expectedName, result.Name);
    }
}
