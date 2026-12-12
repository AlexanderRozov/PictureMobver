namespace PictureMobver.App.Gallery;

/// <summary>
/// Executes viewer shutdown operations independently so one failed cleanup
/// cannot prevent the remaining owned resources from being released.
/// </summary>
internal static class GalleryViewerShutdownCleanup
{
    public static async Task TryRunAsync(
        Func<Task> cleanup,
        Action<Exception, string> logFailure,
        string operation)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        ArgumentNullException.ThrowIfNull(logFailure);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        try
        {
            await cleanup();
        }
        catch (Exception exception)
        {
            logFailure(exception, operation);
        }
    }
}
