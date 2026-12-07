using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;

namespace PictureMobver.Core.Tests;

public sealed class GallerySearchContractTests
{
    [Fact]
    public void GallerySearchRequest_PreservesLegacyConstructorAndQuery()
    {
        var request = new GallerySearchRequest("blue_hair", Page: 2, PageSize: 50);

        Assert.Equal("blue_hair", request.ToQueryText());
        Assert.Equal(2, request.Page);
        Assert.Equal(50, request.PageSize);
    }

    [Fact]
    public void GallerySearchRequest_CombinesStructuredFiltersDeterministically()
    {
        var request = new GallerySearchRequest(
            "anime girl",
            Filters: new Dictionary<string, string>
            {
                ["rating"] = "safe",
                ["atleast"] = "3840x2160",
                ["category"] = "anime"
            });

        Assert.Equal("anime girl atleast:3840x2160 category:anime rating:safe", request.ToQueryText());
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad key")]
    [InlineData("bad:key")]
    public void GallerySearchRequest_RejectsInvalidFilterKeys(string key)
    {
        var request = new GallerySearchRequest(
            "landscape",
            Filters: new Dictionary<string, string> { [key] = "safe" });

        Assert.Throws<ArgumentException>(() => request.ToQueryText());
    }

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    public void GallerySearchRequest_RejectsInvalidFilterValues(string value)
    {
        var request = new GallerySearchRequest(
            "landscape",
            Filters: new Dictionary<string, string> { ["rating"] = value });

        Assert.Throws<ArgumentException>(() => request.ToQueryText());
    }

    [Fact]
    public void LegacyProviderGetsConservativeDefaultCapabilities()
    {
        var provider = new LegacyProvider();

        Assert.True(provider.Capabilities.SupportsSearch);
        Assert.True(provider.Capabilities.SupportsPagination);
        Assert.False(provider.Capabilities.SupportsAuthentication);
        Assert.Empty(provider.Capabilities.SupportedFilters);
    }

    private sealed class LegacyProvider : IGallerySourceProvider
    {
        public string SourceId => "legacy-test";
        public string DisplayName => "Legacy test";
        public Task<GallerySearchPage> SearchAsync(GallerySearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GallerySearchPage(Array.Empty<GalleryPost>(), 1, false));
        public Task<IReadOnlyList<string>> SuggestTagsAsync(string prefix, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<Stream> OpenReadAsync(Uri mediaUri, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(Stream.Null);
        public Task<string> DownloadAsync(GalleryPost post, string destinationDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }
}
