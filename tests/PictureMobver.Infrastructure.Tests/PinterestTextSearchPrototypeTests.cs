using PictureMobver.Infrastructure.Sources.Pinterest;

namespace PictureMobver.Infrastructure.Tests;

public sealed class PinterestTextSearchPrototypeTests
{
    [Fact]
    public void Builds_official_partner_search_uri_with_encoded_bookmark()
    {
        var uri = PinterestTextSearchPrototype.BuildUri(
            "blue landscape",
            "us",
            limit: 50,
            bookmark: "next/token==",
            locale: "en-US");

        Assert.Equal("https", uri.Scheme);
        Assert.Equal("api.pinterest.com", uri.Host);
        Assert.Equal("/v5/search/partner/pins", uri.AbsolutePath);
        Assert.Contains("term=blue%20landscape", uri.Query);
        Assert.Contains("country_code=US", uri.Query);
        Assert.Contains("limit=50", uri.Query);
        Assert.Contains("bookmark=next%2Ftoken%3D%3D", uri.Query);
        Assert.Contains("locale=en-US", uri.Query);
    }

    [Theory]
    [InlineData("XX")]
    [InlineData("")]
    public void Rejects_unsupported_country_code(string countryCode)
    {
        Assert.Throws<ArgumentException>(() =>
            PinterestTextSearchPrototype.BuildUri("test", countryCode));
    }

    [Fact]
    public void Rejects_limits_above_partner_endpoint_maximum()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PinterestTextSearchPrototype.BuildUri("test", "US", limit: 51));
    }
}
