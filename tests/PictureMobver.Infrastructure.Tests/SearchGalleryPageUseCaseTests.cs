using PictureMobver.Application.Gallery;
using PictureMobver.Application.Sources;
using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Tests;

public sealed class SearchGalleryPageUseCaseTests
{
    [Fact]
    public async Task ExecuteAsync_RetriesTransientFailureAndReturnsPage()
    {
        var provider = new SearchUseCaseRetryTestProvider();
        var registry = new GallerySourceProviderRegistry([provider]);
        var useCase = new SearchGalleryPageUseCase(registry);

        var result = await useCase.ExecuteAsync(
            provider.SourceId,
            new GallerySearchRequest("test"));

        Assert.Equal(2, provider.Calls);
        Assert.Equal(1, result.Page);
        Assert.Single(result.Posts);
    }

    [Fact]
    public async Task ExecuteAsync_HonorsRetryAfterWithoutLeakingRetryPolicyIntoUi()
    {
        var provider = new SearchUseCaseRetryTestProvider();
        var useCase = new SearchGalleryPageUseCase(
            new GallerySourceProviderRegistry([provider]));

        var result = await useCase.ExecuteAsync(
            provider.SourceId,
            new GallerySearchRequest("test"));

        Assert.Equal(2, provider.Calls);
        Assert.Single(result.Posts);
    }

    [Fact]
    public async Task ExecuteAsync_TimesOutAnUnresponsiveProviderAndReturnsAnError()
    {
        var provider = new TimeoutSearchTestProvider();
        var useCase = new SearchGalleryPageUseCase(
            new GallerySourceProviderRegistry([provider]),
            requestTimeout: TimeSpan.FromMilliseconds(25));

        var error = await Assert.ThrowsAsync<IOException>(() =>
            useCase.ExecuteAsync(provider.SourceId, new GallerySearchRequest("test")));

        Assert.Contains("timed-out attempts", error.Message);
        Assert.Equal(3, provider.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsUnknownSource()
    {
        var useCase = new SearchGalleryPageUseCase(new GallerySourceProviderRegistry([]));

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            useCase.ExecuteAsync("missing", new GallerySearchRequest("test")));
    }

    
}
