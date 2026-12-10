using PictureMobver.Application.Gallery;
using PictureMobver.Core.Models;
using Xunit;

namespace PictureMobver.Application.Tests.Gallery;

public sealed class GallerySequentialMediaProcessorTests
{
    [Fact]
    public async Task ProcessAsync_LoadsVerifiesAndSavesMatchingMedia()
    {
        var post = CreatePost();
        var saveCalls = 0;

        var result = await new GallerySequentialMediaProcessor().ProcessAsync(
            post,
            postIndex: 2,
            mediaIndex: 1,
            loadAsync: (postIndex, mediaIndex, _) =>
            {
                Assert.Equal(2, postIndex);
                Assert.Equal(1, mediaIndex);
                return Task.CompletedTask;
            },
            getLoadedMedia: () => new GallerySequentialLoadedMedia(
                post.SourceId, post.Id, 1, IsSample: true),
            saveAsync: _ =>
            {
                saveCalls++;
                return Task.CompletedTask;
            },
            getSaveResult: () => new GallerySequentialSaveResult(true, "C:/gallery/post_1.jpg"));

        Assert.True(result.Succeeded);
        Assert.True(result.IsSample);
        Assert.Equal("C:/gallery/post_1.jpg", result.SavedPath);
        Assert.Equal(1, saveCalls);
    }

    [Fact]
    public async Task ProcessAsync_DoesNotSaveMediaWhenIdentityDoesNotMatch()
    {
        var post = CreatePost();
        var saveCalls = 0;

        var result = await new GallerySequentialMediaProcessor().ProcessAsync(
            post,
            0,
            0,
            (_, _, _) => Task.CompletedTask,
            () => new GallerySequentialLoadedMedia(post.SourceId, post.Id + 1, 0, false),
            _ =>
            {
                saveCalls++;
                return Task.CompletedTask;
            },
            () => new GallerySequentialSaveResult(true, "ignored.jpg"));

        Assert.False(result.Succeeded);
        Assert.Equal(0, saveCalls);
    }

    private static GalleryPost CreatePost() =>
        new("danbooru", 42, "https://example.test/preview.jpg",
            "https://example.test/original.jpg", [], 640, 480, 123, null, ".jpg");
}
