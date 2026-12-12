using PictureMobver.App.Gallery;
using Xunit;

namespace PictureMobver.App.Tests;

public sealed class GalleryViewerShutdownCleanupTests
{
    [Fact]
    public async Task Failed_staged_file_cleanup_does_not_prevent_bitmap_player_and_cache_cleanup()
    {
        var completed = new List<string>();
        var logged = new List<(Exception Exception, string Operation)>();

        await GalleryViewerShutdownCleanup.TryRunAsync(
            () => throw new IOException("File is locked."),
            (exception, operation) => logged.Add((exception, operation)),
            "delete staged media");

        await GalleryViewerShutdownCleanup.TryRunAsync(
            () =>
            {
                completed.Add("bitmap");
                return Task.CompletedTask;
            },
            (exception, operation) => logged.Add((exception, operation)),
            "dispose bitmap");

        await GalleryViewerShutdownCleanup.TryRunAsync(
            () =>
            {
                completed.Add("animation");
                return Task.CompletedTask;
            },
            (exception, operation) => logged.Add((exception, operation)),
            "dispose animation player");

        await GalleryViewerShutdownCleanup.TryRunAsync(
            () =>
            {
                completed.Add("media-session");
                return Task.CompletedTask;
            },
            (exception, operation) => logged.Add((exception, operation)),
            "dispose media session");

        Assert.Equal(new[] { "bitmap", "animation", "media-session" }, completed);
        var failure = Assert.Single(logged);
        Assert.IsType<IOException>(failure.Exception);
        Assert.Equal("delete staged media", failure.Operation);
    }

    [Fact]
    public async Task Synchronous_cleanup_exception_is_logged_and_swallowed()
    {
        Exception? loggedException = null;

        await GalleryViewerShutdownCleanup.TryRunAsync(
            () => throw new ObjectDisposedException("test"),
            (exception, _) => loggedException = exception,
            "stop animation");

        Assert.IsType<ObjectDisposedException>(loggedException);
    }
}
