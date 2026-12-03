using System.Text;

namespace PictureMobver.App;

/// <summary>
/// Writes X collection diagnostics beside the application's SQLite databases.
/// Sensitive browser data, post text, and media URLs are intentionally never logged.
/// </summary>
internal static class XCollectionDiagnostics
{
    private static readonly object Sync = new();

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PictureMobver",
        "x-collection.log");

    public static void Log(string message, Exception? exception = null)
    {
        try
        {
            var directory = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var line = new StringBuilder()
                .Append(DateTimeOffset.Now.ToString("O"))
                .Append(" [")
                .Append(Environment.CurrentManagedThreadId)
                .Append("] ")
                .Append(message);

            if (exception is not null)
                line.Append(" exception=").Append(exception);

            lock (Sync)
                File.AppendAllText(LogPath, line.AppendLine().ToString(), Encoding.UTF8);
        }
        catch
        {
            // Diagnostics must never interrupt collection or downloads.
        }
    }
}
